using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Windows;

public partial class MemberInfoWindow
{
    // ── Cache helpers (all caches keyed by MemberKey) ───────────────────────

    /// <summary>
    /// A member's identity for the result caches: ContentId plus the name and world the lookup used. When a
    /// re-verify finds a rename or world transfer, the key changes, so the stale result is no longer shown
    /// and the player counts as not looked up yet (auto-fetch or the lookup button covers them again).
    /// </summary>
    private readonly record struct MemberKey(ulong ContentId, string Name, string World);

    private static MemberKey KeyOf(PartyMemberInfo m) => new(m.ContentId, m.Name, m.World);

    /// <summary>Members eligible for a lookup: a resolved name with a usable ContentId (the cache key).</summary>
    private static bool IsLookupEligible(PartyMemberInfo m) =>
        m.IsResolved
        && m.ContentId != 0
        && !string.IsNullOrWhiteSpace(m.Name);  // matches the service's own empty-name skip; avoids a member
                                                 // that never gets a cached result being re-fetched every frame

    /// <summary>Eligible members whose FFLogs result isn't cached yet — plus, when <paramref name="includeFailed"/>,
    /// those whose last lookup failed (so a manual retry re-covers them). This is the set a fetch should cover.</summary>
    private List<PartyMemberInfo> FfMembersToFetch(IReadOnlyList<PartyMemberInfo> members, bool includeFailed)
    {
        var list = new List<PartyMemberInfo>();
        foreach (var m in members)
        {
            if (!IsLookupEligible(m))
            {
                continue;
            }

            if (!fflogsEncounterCache.TryGetValue(KeyOf(m), out var cached))
            {
                list.Add(m);
            }
            else if (includeFailed && cached?.LookupFailed == true)
            {
                list.Add(m);
            }
        }

        return list;
    }

    /// <summary>Eligible members whose Tomestone info isn't cached yet.</summary>
    private List<PartyMemberInfo> TsMembersToFetch(IReadOnlyList<PartyMemberInfo> members)
    {
        var list = new List<PartyMemberInfo>();
        foreach (var m in members)
        {
            if (IsLookupEligible(m) && !tomestoneInfoCache.ContainsKey(KeyOf(m)))
            {
                list.Add(m);
            }
        }

        return list;
    }

    /// <summary>
    /// Fetches FFLogs data for the given members and stores each result in the cache keyed by player identity (MemberKey), so a
    /// later roster change keeps every other player's data and only genuinely-new members are re-queried.
    /// A member FFLogs doesn't know is re-checked for a new name or world and, if one is found, looked up again
    /// under it (as upstream).
    /// </summary>
    private async Task FetchFFLogsForAsync(List<PartyMemberInfo> toFetch)
    {
        // Capture the cache instance now: if the duty changes mid-fetch the UI thread swaps the field for a
        // fresh dictionary, and this (old-duty) task must keep writing into the OLD one — which is then
        // discarded — so it can never leak old-duty results into the new duty's cache.
        var cache = fflogsEncounterCache;
        var partyFinder = plugin.PartyFinderManager;
        var dutyId = partyFinder.CurrentDutyId;
        var dutyName = partyFinder.LookupDutyName;
        var renamed = new List<PartyMemberInfo>();
        try
        {
            await LookUpFFLogsAsync(toFetch, dutyId, dutyName, cache);

            // Members FFLogs doesn't know are re-checked together, not one plate request after another.
            var refreshes = new List<Task<PartyMemberInfo?>>();
            foreach (var member in toFetch)
            {
                if (cache.TryGetValue(KeyOf(member), out var result) && result is { CharacterNotFound: true })
                {
                    refreshes.Add(partyFinder.RefreshMemberAsync(member));
                }
            }

            foreach (var current in await Task.WhenAll(refreshes))
            {
                if (current != null)
                {
                    renamed.Add(current);
                }
            }

            if (renamed.Count > 0)
            {
                await LookUpFFLogsAsync(renamed, dutyId, dutyName, cache);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[OverlayWindow] FFLogs batch lookup failed.");

            // Mark any member left without a result as a retryable failure, so auto-fetch doesn't loop on them
            // (they now have an entry) while the button — which includes failed members — can still retry.
            MarkFailed(toFetch);
            MarkFailed(renamed);
        }
        finally
        {
            fflogsBatchInProgress = false;
        }

        void MarkFailed(List<PartyMemberInfo> members)
        {
            foreach (var m in members)
            {
                cache.TryAdd(KeyOf(m), EncounterParseResult.Failed);
            }
        }
    }

    /// <summary>
    /// Uses an encounter-specific batch when the duty is mapped, else a general zone-parse fallback. Renders
    /// progressively via the per-member callback.
    /// </summary>
    private async Task LookUpFFLogsAsync(
        List<PartyMemberInfo> members, uint dutyId, string dutyName, ConcurrentDictionary<MemberKey, EncounterParseResult?> cache)
    {
        var service = plugin.FFLogsService;
        if (!FFLogsEncounters.GetEncounterIdsForDuty(dutyId, dutyName).HasValue)
        {
            // Fallback: batched general zone parse in one request.
            foreach (var (index, result) in await service.GetOverallParsesAsync(members))
            {
                cache[KeyOf(members[index])] = result;
            }

            return;
        }

        var results = await service.GetEncounterDataAsync(
            members,
            dutyId,
            dutyName,
            onMemberUpdated: (index, result) =>
            {
                if (index >= 0 && index < members.Count)
                {
                    cache[KeyOf(members[index])] = result;
                }
            });

        foreach (var (index, result) in results)
        {
            if (index >= 0 && index < members.Count)
            {
                cache[KeyOf(members[index])] = result;
            }
        }
    }

    /// <summary>
    /// Fetches Tomestone info for the given members, storing each result in the cache keyed by player identity (MemberKey).
    /// Passes the current duty name so the API can return encounter-specific data.
    /// </summary>
    private async Task FetchTomestoneForAsync(List<PartyMemberInfo> toFetch)
    {
        // Capture the cache instance (see FetchFFLogsForAsync) so a mid-fetch duty change can't leak results
        // into the new duty's cache.
        var cache = tomestoneInfoCache;
        try
        {
            var partyFinder = plugin.PartyFinderManager;
            var dutyName = partyFinder.LookupDutyName;
            var service = plugin.TomestoneService;
            var tasks = new Task[toFetch.Count];
            for (var i = 0; i < toFetch.Count; i++)
            {
                tasks[i] = FetchMemberAsync(toFetch[i]);
            }

            await Task.WhenAll(tasks);

            async Task FetchMemberAsync(PartyMemberInfo member)
            {
                var info = cache[KeyOf(member)] = await service.GetCharacterInfoAsync(member.Name, member.World, dutyName);
                if (info is { NotFound: true } && await partyFinder.RefreshMemberAsync(member) is { } renamed)
                {
                    cache[KeyOf(renamed)] = await service.GetCharacterInfoAsync(renamed.Name, renamed.World, dutyName);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[OverlayWindow] Tomestone batch lookup failed.");
        }
        finally
        {
            tomestoneBatchInProgress = false;
        }
    }
}
