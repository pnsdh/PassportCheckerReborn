using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

/// <summary>
/// An overlay window that shows FFLogs parse data for current party members,
/// attached to the in-game Party Members UI element (_PartyList) or as a free-floating window.
/// </summary>
public partial class PartyListWindow(Plugin plugin) : M3Window("Party Member Info##PFCheckerPartyList", LockedFlags)
{
    // Unbound: the user can move the window. Otherwise it is locked beside the party list.
    private const ImGuiWindowFlags FreeFlags = ImGuiWindowFlags.NoTitleBar
        | ImGuiWindowFlags.NoScrollbar
        | ImGuiWindowFlags.AlwaysAutoResize;

    private const ImGuiWindowFlags LockedFlags = FreeFlags | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove;

    // The normal party list, then the cross-world one.
    private static readonly string[] PartyListAddons = ["_PartyList", "_CrossWorldPartyList"];

    private readonly Plugin plugin = plugin;

    // The party the results below belong to, taken from PartyMonitor when the lookup context changes.
    private IReadOnlyList<PartyMemberInfo> members = [];

    // Results by row in members. A lookup applies its results only if lookupSerial is still the one it started
    // under, so one that finishes after the party or the duty changed can't overwrite the new results.
    private Dictionary<int, EncounterParseResult?> fflogsResults = [];
    private Dictionary<int, TomestoneCharacterInfo?> tomestoneResults = [];
    private bool fflogsLoading;
    private bool tomestoneLoading;

    private int lookupSerial;
    private LookupContext? lookupContext;

    // Fork: the duty (display label) the current results were looked up for, so the header names that duty even
    // after the selection or the browsed Party Finder listing moves on. Null while there are no results.
    private string? resultsDutyLabel;

    // Duty picker for encounter-specific lookups: display labels (localised) and their internal English keys.
    private string[] dutyNames = [];
    private string[] dutyKeys = [];
    private int selectedDutyIndex;

    // Cached overlay size from the previous frame, used for Left and Above positioning.
    private Vector2 lastWindowSize = new(310, 200);

    // Plugin.ManageWindowStates opens this while in a party; it draws while there is a party to show or the
    // party list is on screen.
    public override unsafe bool DrawConditions()
    {
        return plugin.PartyMonitor.Members.Count > 0 || FindPartyListAddon() != null;
    }

    // M3Window pushes the theme (at M3Window.DefaultDensity) around this.
    protected override void PreDrawThemed()
    {
        // An overlay pinned or made click-through (e.g. from Dalamud's window menu) can't be undone from here.
        AllowPinning = false;
        AllowClickthrough = false;
        if (IsPinned || IsClickthrough)
        {
            IsPinned = false;
            IsClickthrough = false;
        }

        var position = Plugin.Configuration.PartyListOverlayPosition;
        if (position == PartyListOverlayPosition.Unbound)
        {
            Flags = FreeFlags;
            Position = null;
            return;
        }

        Flags = LockedFlags;
        PositionBeside(position);
    }

    private static unsafe AtkUnitBase* FindPartyListAddon()
    {
        foreach (var name in PartyListAddons)
        {
            var addonPtr = Plugin.GameGui.GetAddonByName(name, 1);
            if (!addonPtr.IsNull && ((AtkUnitBase*)addonPtr.Address)->IsVisible)
            {
                return (AtkUnitBase*)addonPtr.Address;
            }
        }

        return null;
    }

    private unsafe void PositionBeside(PartyListOverlayPosition position)
    {
        var addon = FindPartyListAddon();
        if (addon == null)
        {
            return;
        }

        var viewport = ImGui.GetMainViewport();
        var left = viewport.Pos.X + addon->X;
        var top = viewport.Pos.Y + addon->Y;

        switch (position)
        {
            case PartyListOverlayPosition.Left:
                // Anchored by its top-right corner, so the window grows leftward and never covers the party list.
                var right = MathF.Min(MathF.Max(left - 10f, viewport.Pos.X + lastWindowSize.X), viewport.Pos.X + viewport.Size.X);
                ImGui.SetNextWindowPos(new Vector2(right, top), ImGuiCond.Always, new Vector2(1f, 0f));
                Position = null;
                break;

            case PartyListOverlayPosition.Right:
                Position = new Vector2(left + addon->GetScaledWidth(true) + 5f, top);
                break;

            case PartyListOverlayPosition.Above:
                Position = new Vector2(left, MathF.Max(top - lastWindowSize.Y - 5f, viewport.Pos.Y));
                break;

            case PartyListOverlayPosition.Below:
                Position = new Vector2(left, top + addon->GetScaledHeight(true) + 5f);
                break;
        }
    }

    public override void Draw()
    {
        var cfg = Plugin.Configuration;
        if (dutyNames.Length == 0)
        {
            InitializeDutyList();
        }

        UpdateLookupContext(cfg);
        if (members.Count == 0)
        {
            OverlayWidgets.EmptyState(FontAwesomeIcon.HourglassHalf, Loc.T("Waiting for party data…"));
            return;
        }

        // The duty the results are for; before any lookup, the one a lookup would use now.
        var dutyName = resultsDutyLabel ?? CurrentDutyLabel;
        if (OverlayWidgets.PartyHeader(string.IsNullOrWhiteSpace(dutyName) ? null : dutyName,
                Loc.T("Hide the party list overlay. Turn it back on in settings or with /pcrparty.")))
        {
            cfg.ShowPartyListOverlay = false;
            cfg.Save();
            return;
        }

        ImGui.Dummy(new Vector2(0f, M3.Space1));
        DrawMemberTable(cfg);

        if (fflogsLoading || tomestoneLoading)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            var loadingText = fflogsLoading && tomestoneLoading
                ? Loc.T("Loading FFLogs & Tomestone data…")
                : fflogsLoading
                    ? Loc.T("Loading FFLogs data…")
                    : Loc.T("Loading Tomestone data…");
            OverlayWidgets.StatusLine(FontAwesomeIcon.HourglassHalf, loadingText);
        }

        ImGui.Dummy(new Vector2(0f, M3.Space1));
        if (OverlayWidgets.DutySelector("##party_duty_select", ref selectedDutyIndex, dutyNames))
        {
            UpdateLookupContext(cfg);
        }

        // Manual mode: the party is looked up only from these buttons.
        if (!cfg.PartyListAutoLookup)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            var (tomestone, fflogs) = OverlayWidgets.LookupButtons(cfg, tomestoneLoading, fflogsLoading);
            if (tomestone)
            {
                LookUpTomestone();
            }

            if (fflogs)
            {
                LookUpFFLogs();
            }
        }
        else if (HasFailedLookups(cfg, out var tomestoneFailed, out var fflogsFailed))
        {
            // Fork: automatic mode has no buttons, so a lookup that failed would otherwise stay failed until the
            // party or the duty changes. Offer the failed service's button to look the party up again.
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            if (tomestoneFailed && OverlayWidgets.TomestoneLookupButton(cfg, tomestoneLoading).Draw("##ts_retry"))
            {
                LookUpTomestone();
            }

            if (tomestoneFailed && fflogsFailed)
            {
                ImGui.SameLine(0f, M3.Space2);
            }

            if (fflogsFailed && OverlayWidgets.FFLogsLookupButton(cfg, fflogsLoading).Draw("##ff_retry"))
            {
                LookUpFFLogs();
            }
        }

        lastWindowSize = ImGui.GetWindowSize();
    }

    // The duty picker's selection by its display label (localised), otherwise the browsed listing's duty.
    private string? CurrentDutyLabel
        => selectedDutyIndex > 0 && selectedDutyIndex < dutyNames.Length
            ? dutyNames[selectedDutyIndex]
            : plugin.PartyFinderManager.CurrentDutyName;

    /// <summary>Whether a finished lookup left a member failed, per service that is still enabled.</summary>
    private bool HasFailedLookups(Configuration cfg, out bool tomestone, out bool fflogs)
    {
        tomestone = false;
        fflogs = false;

        if (!tomestoneLoading && cfg.EnableTomestoneIntegration && cfg.HasTomestoneKey())
        {
            foreach (var result in tomestoneResults.Values)
            {
                if (result is { LookupFailed: true })
                {
                    tomestone = true;
                    break;
                }
            }
        }

        if (!fflogsLoading && cfg.EnableFFLogsIntegrationOverlay && cfg.HasFFLogsCredentials())
        {
            foreach (var result in fflogsResults.Values)
            {
                if (result is { LookupFailed: true })
                {
                    fflogs = true;
                    break;
                }
            }
        }

        return tomestone || fflogs;
    }

    private void DrawMemberTable(Configuration cfg)
    {
        // A service's column appears once its lookup has returned.
        var hasTomestone = cfg.EnableTomestoneIntegration && cfg.HasTomestoneKey() && tomestoneResults.Count > 0;
        var hasFFLogs = cfg.EnableFFLogsIntegrationOverlay && cfg.HasFFLogsCredentials() && fflogsResults.Count > 0;
        if (!OverlayWidgets.BeginMemberTable("##PartyMemberTable", hasTomestone, hasFFLogs))
        {
            return;
        }

        for (var i = 0; i < members.Count; i++)
        {
            DrawMemberRow(members[i], i, cfg, hasTomestone, hasFFLogs);
        }

        ImGui.EndTable();
    }

    private void DrawMemberRow(PartyMemberInfo member, int index, Configuration cfg, bool hasTomestone, bool hasFFLogs)
    {
        using var id = ImRaii.PushId(index);
        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        if (cfg.ShowPartyJobIcons)
        {
            OverlayWidgets.JobIcon(member.JobAbbreviation);
            ImGui.SameLine();
        }

        if (string.IsNullOrEmpty(member.World))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(member.Name);
        }
        else
        {
            OverlayWidgets.PlayerLink($"{member.Name}@{member.World}", member);
        }

        if (hasTomestone)
        {
            ImGui.TableNextColumn();
            if (tomestoneResults.TryGetValue(index, out var tomestone))
            {
                OverlayWidgets.TomestoneCell(tomestone);
            }
        }

        if (hasFFLogs)
        {
            ImGui.TableNextColumn();
            if (fflogsResults.TryGetValue(index, out var fflogs))
            {
                OverlayWidgets.FFLogsCell(fflogs, member);
            }
        }
    }
}
