using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.PartyFinder;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Windows;

public partial class PartyListWindow
{
    /// <summary>
    /// What the results belong to. When any part changes, the results are dropped (and, in automatic mode, the
    /// party is looked up again). In manual mode the duty the lookups would use is part of it, so results never
    /// stand under a different duty (as upstream); automatic mode leaves it out so browsing Party Finder
    /// listings doesn't spend a lookup on every listing.
    /// </summary>
    private readonly record struct LookupContext(
        int MembersVersion, string? SelectedDuty, bool AutoLookup, string? TomestoneDuty, uint FFLogsDutyId, string? FFLogsDuty);

    // The duty picker's selection as an internal English key, or null for "(None)".
    private string? SelectedDutyName => selectedDutyIndex > 0 && selectedDutyIndex < dutyKeys.Length ? dutyKeys[selectedDutyIndex] : null;

    // The duty Tomestone is asked about: the selection, otherwise the PF listing's.
    private string? TomestoneDutyName => SelectedDutyName ?? plugin.PartyFinderManager.LookupDutyName;

    // The duty FFLogs is asked about: the selection, otherwise the PF listing's.
    private (uint DutyId, string? DutyName) FFLogsDuty
        => SelectedDutyName is { } selected
            ? (0, selected)
            : (plugin.PartyFinderManager.CurrentDutyId, plugin.PartyFinderManager.LookupDutyName);

    /// <summary>
    /// Initializes the duty name dropdown list from both FFLogs and Tomestone duty maps.
    /// </summary>
    private void InitializeDutyList()
    {
        // Each option: internal Key = English duty name (used for FFLogs/Tomestone lookups),
        // display Label = the game's localised name resolved from the DutyId (Korean on KR, etc.).
        var options = new List<(string Label, string Key)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (dutyId, name) in FFLogsEncounters.GetSupportedDuties())
        {
            if (!seen.Add(name))
            {
                continue;
            }

            var localized = PartyFinderManager.GetDutyName(dutyId);
            options.Add((string.IsNullOrWhiteSpace(localized) ? name : localized, name));
        }

        // Tomestone duties have no DutyId in our data, so they fall back to their English name.
        // Skip them entirely on the KR client, where Tomestone is unavailable.
        if (!Plugin.IsKoreanClient)
        {
            foreach (var name in TomestoneEncounters.SupportedDutyNames)
            {
                if (seen.Add(name))
                {
                    options.Add((name, name));
                }
            }
        }

        options.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
        options.Insert(0, (Loc.T("(None)"), string.Empty));

        dutyNames = new string[options.Count];
        dutyKeys = new string[options.Count];
        for (var i = 0; i < options.Count; i++)
        {
            dutyNames[i] = options[i].Label;
            dutyKeys[i] = options[i].Key;
        }

        selectedDutyIndex = 0;
    }

    /// <summary>
    /// Starts over when the lookup context changes: takes the party PartyMonitor reports, drops the old results
    /// and, in automatic mode, looks the new party up.
    /// </summary>
    private void UpdateLookupContext(Configuration cfg)
    {
        var monitor = plugin.PartyMonitor;
        var auto = cfg.PartyListAutoLookup;
        var (ffDutyId, ffDuty) = auto ? (0u, null) : FFLogsDuty;
        var context = new LookupContext(monitor.Version, SelectedDutyName, auto, auto ? null : TomestoneDutyName, ffDutyId, ffDuty);
        if (lookupContext == context)
        {
            return;
        }

        lookupContext = context;
        members = monitor.Members;
        lookupSerial++;
        fflogsResults = [];
        tomestoneResults = [];
        fflogsLoading = false;
        tomestoneLoading = false;
        resultsDutyLabel = null;

        if (auto && members.Count > 0)
        {
            if (cfg.EnableFFLogsIntegrationOverlay && cfg.HasFFLogsCredentials())
            {
                LookUpFFLogs();
            }

            if (cfg.EnableTomestoneIntegration && cfg.HasTomestoneKey())
            {
                LookUpTomestone();
            }
        }
    }

    /// <summary>Drops the FFLogs results and looks the party up again.</summary>
    private void LookUpFFLogs()
    {
        var (dutyId, dutyName) = FFLogsDuty;
        fflogsResults = [];
        fflogsLoading = true;
        resultsDutyLabel = CurrentDutyLabel;
        _ = LookUpFFLogsAsync(members, dutyId, dutyName, lookupSerial);
    }

    /// <summary>Drops the Tomestone results and looks the party up again.</summary>
    private void LookUpTomestone()
    {
        tomestoneResults = [];
        tomestoneLoading = true;
        resultsDutyLabel = CurrentDutyLabel;
        _ = LookUpTomestoneAsync(members, TomestoneDutyName, lookupSerial);
    }

    /// <summary>
    /// Fetches FFLogs data for all party members: encounter-specific when the duty is mapped, otherwise the
    /// general zone parse.
    /// </summary>
    private async Task LookUpFFLogsAsync(IReadOnlyList<PartyMemberInfo> party, uint dutyId, string? dutyName, int serial)
    {
        var results = new Dictionary<int, EncounterParseResult?>();
        try
        {
            var encounterIds = FFLogsEncounters.GetEncounterIdsForDuty(dutyId, dutyName);

            if (encounterIds.HasValue)
            {
                // Aggregates P1/P2 and, for Ultimates, kills/parses across every expansion's listing.
                foreach (var (index, result) in await plugin.FFLogsService.GetEncounterDataAsync(party, dutyId, dutyName))
                {
                    results[index] = result;
                }

                for (var i = 0; i < party.Count; i++)
                {
                    results.TryAdd(i, EncounterParseResult.NoLogs);
                }
            }
            else
            {
                // Fallback: batched general zone parse in one request.
                foreach (var (index, result) in await plugin.FFLogsService.GetOverallParsesAsync(party))
                {
                    results[index] = result;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyListWindow] FFLogs batch lookup failed.");
        }

        // Fork: a member left without a result failed, so it shows as such and can be looked up again.
        for (var i = 0; i < party.Count; i++)
        {
            results.TryAdd(i, EncounterParseResult.Failed);
        }

        await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (serial == lookupSerial)
            {
                fflogsResults = results;
                fflogsLoading = false;
            }
        });
    }

    /// <summary>
    /// Fetches Tomestone character info for all party members in a batch, for the given duty's
    /// encounter-specific data.
    /// </summary>
    private async Task LookUpTomestoneAsync(IReadOnlyList<PartyMemberInfo> party, string? dutyName, int serial)
    {
        var results = new Dictionary<int, TomestoneCharacterInfo?>();
        try
        {
            var tasks = new Task<TomestoneCharacterInfo?>[party.Count];
            for (var i = 0; i < party.Count; i++)
            {
                tasks[i] = plugin.TomestoneService.GetCharacterInfoAsync(party[i].Name, party[i].World, dutyName);
            }

            var infos = await Task.WhenAll(tasks);
            for (var i = 0; i < infos.Length; i++)
            {
                results[i] = infos[i];
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyListWindow] Tomestone batch lookup failed.");

            // Fork: the whole lookup failed, so every member shows as failed and can be looked up again.
            for (var i = 0; i < party.Count; i++)
            {
                results[i] = new TomestoneCharacterInfo { LookupFailed = true };
            }
        }

        await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (serial == lookupSerial)
            {
                tomestoneResults = results;
                tomestoneLoading = false;
            }
        });
    }
}
