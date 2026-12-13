using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.PartyFinder;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

/// <summary>
/// The member-info overlay that appears alongside the Party Finder detail pane.
/// It lists all current party-finder members (fetched via
/// <see cref="PartyFinderManager"/>) and, via two shared buttons below the
/// player list, performs batch Tomestone / FFLogs lookups for every member at once.
/// </summary>
public partial class MemberInfoWindow(Plugin plugin) : M3Window("PF Member Info##PFCheckerOverlay",
           ImGuiWindowFlags.NoTitleBar |
               ImGuiWindowFlags.NoResize |
               ImGuiWindowFlags.NoMove |
               ImGuiWindowFlags.NoScrollbar |
               ImGuiWindowFlags.AlwaysAutoResize)
{
    private const float AddonGap = 10f;

    // How long the "Resolving player names" button takes to cross-fade into the lookup buttons.
    private const double LookupRevealDuration = 0.22;

    private readonly Plugin plugin = plugin;

    // Per-member caches keyed by player identity (MemberKey), NOT row index — so when the listing's roster
    // shifts (a member joins/leaves) each player keeps their own result and only genuinely-new members are
    // fetched; nothing is misattributed to a shifted row and the display doesn't flicker. Cleared only when
    // the DUTY changes (the cached encounter data no longer applies).
    // ConcurrentDictionary: the background batch tasks write entries (progressively) while the UI thread reads
    // them each frame.
    private ConcurrentDictionary<MemberKey, EncounterParseResult?> fflogsEncounterCache = new();
    private bool fflogsBatchInProgress;

    private ConcurrentDictionary<MemberKey, TomestoneCharacterInfo?> tomestoneInfoCache = new();
    private bool tomestoneBatchInProgress;

    // The duty the caches currently hold data for. When it changes the caches are cleared (the per-player
    // encounter results no longer apply). Tracks the NAME too so id-0 content that is mapped only by name and
    // shares dutyId 0 across different duties still invalidates correctly.
    private uint lastFetchDutyId;
    private string lastFetchDutyName = string.Empty;

    // Cached size of this overlay window from the previous frame, used for clamping in PreDraw
    private Vector2 lastWindowSize = new(300f, 200f);

    // The lookup buttons' cross-fade: whether last frame drew the resolving button, when the fade started, and
    // its progress (0..1, 1 = done).
    private bool drewResolvingButton;
    private double? lookupRevealStart;
    private float lookupReveal = 1f;

    // M3Window pushes the theme (at M3Window.DefaultDensity) around this.
    protected override unsafe void PreDrawThemed()
    {
        // An overlay pinned or made click-through can't be undone from here, so neither is offered (as upstream).
        AllowPinning = false;
        AllowClickthrough = false;
        IsPinned = false;
        IsClickthrough = false;

        // Beside the PF detail pane (LookingForGroupDetail). Without it the window isn't positioned.
        var addonPtr = Plugin.GameGui.GetAddonByName("LookingForGroupDetail", 1);
        if (addonPtr.IsNull)
        {
            return;
        }

        var addon = (AtkUnitBase*)addonPtr.Address;
        if (!addon->IsVisible)
        {
            return;
        }

        UpdateLookupReveal();

        // Clamped to the screen using the previous frame's size.
        var viewport = ImGui.GetMainViewport();
        var screenLeft = viewport.Pos.X;
        var screenRight = viewport.Pos.X + viewport.Size.X;
        var top = viewport.Pos.Y + addon->Y;

        if (Plugin.Configuration.ShowOverlayOnLeftSide)
        {
            // Anchored by its top-right corner, so the window grows leftward and never covers the pane.
            var right = MathF.Min(MathF.Max(screenLeft + addon->X - AddonGap, screenLeft + lastWindowSize.X), screenRight);
            ImGui.SetNextWindowPos(new Vector2(right, top), ImGuiCond.Always, new Vector2(1f, 0f));
            Position = null;
        }
        else
        {
            var left = screenLeft + addon->X + addon->GetScaledWidth(true) + AddonGap;
            Position = new Vector2(MathF.Max(MathF.Min(left, screenRight - lastWindowSize.X), screenLeft), top);
        }
    }

    public override void Draw()
    {
        drewResolvingButton = false;
        var cfg = Plugin.Configuration;
        var partyFinder = plugin.PartyFinderManager;

        // Clear the caches only when the DUTY changes — the per-player results are keyed to that duty's
        // encounter. A roster change (member joins/leaves) keeps the same duty, so cached players are kept and
        // only new ones get fetched. Key on (id, name) so id-0 mapped-by-name content also invalidates; ignore
        // the fully-blank between-listings state (id 0 AND no name) so we don't wipe on it.
        var dutyId = partyFinder.CurrentDutyId;
        var dutyName = partyFinder.CurrentDutyName;
        if ((dutyId != 0 || !string.IsNullOrEmpty(dutyName))
            && (dutyId != lastFetchDutyId || !string.Equals(dutyName, lastFetchDutyName, StringComparison.Ordinal)))
        {
            lastFetchDutyId = dutyId;
            lastFetchDutyName = dutyName;
            fflogsEncounterCache = new();
            tomestoneInfoCache = new();
        }

        // Hidden only when the duty is positively known (by id or name) not to be high-end.
        if (cfg.OnlyShowOverlayForHighEndDuties
            && !partyFinder.IsHighEndDuty
            && (dutyId > 0 || !string.IsNullOrEmpty(dutyName)))
        {
            OverlayWidgets.EmptyState(FontAwesomeIcon.Filter, Loc.T("Not a high-end duty."));
            return;
        }

        var members = partyFinder.CurrentMembers;

        OverlayWidgets.Header(Loc.T("Member Info"), string.IsNullOrWhiteSpace(dutyName) ? null : dutyName);
        ImGui.Dummy(new Vector2(0f, M3.Space1));

        if (members.Count == 0)
        {
            OverlayWidgets.EmptyState(FontAwesomeIcon.Search, Loc.T("No party finder listing selected."),
                Loc.T("Open a PF detail window to see member info."));
            return;
        }

        // A service's column appears once at least one member has a result from it.
        var tomestoneReady = cfg.EnableTomestoneIntegration && cfg.HasTomestoneKey();
        var fflogsReady = cfg.EnableFFLogsIntegrationOverlay && cfg.HasFFLogsCredentials();
        var hasTomestone = tomestoneReady && HasMemberResults(members, tomestoneInfoCache);
        var hasFFLogs = fflogsReady && HasMemberResults(members, fflogsEncounterCache);

        if (OverlayWidgets.BeginMemberTable("##members_table", hasTomestone, hasFFLogs))
        {
            for (var i = 0; i < members.Count; i++)
            {
                DrawMemberRow(members[i], i, cfg, hasTomestone, hasFFLogs);
            }

            ImGui.EndTable();
        }

        var isResolving = partyFinder.HasPendingMembers;

        // Auto-fetch FFLogs once names are resolved (option). Only members with NO cached entry yet — so a
        // failed lookup (which leaves a LookupFailed entry) isn't auto-retried in a loop, and a member who
        // joins the listing later is picked up automatically without wiping everyone else.
        if (cfg.AutoFetchFFLogsWhenResolved && fflogsReady && !fflogsBatchInProgress && !isResolving)
        {
            var toFetch = FfMembersToFetch(members, includeFailed: false);
            if (toFetch.Count > 0)
            {
                fflogsBatchInProgress = true;
                _ = FetchFFLogsForAsync(toFetch);
            }
        }

        // ── Shared Tomestone / FFLogs buttons below all rows ────────────────
        if (cfg.EnableTomestoneIntegration || cfg.EnableFFLogsIntegrationOverlay)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            DrawLookupButtons(members, cfg, isResolving);
        }

        // While a batch is running, cleared/parsed rows appear first and progression fills in a moment later;
        // a footer note makes clear that more data is still coming so the early rows don't read as "done".
        if (fflogsBatchInProgress || tomestoneBatchInProgress)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            OverlayWidgets.StatusLine(FontAwesomeIcon.HourglassHalf, Loc.T("Fetching more data…"));
        }

        // Capture this frame's window size for use in PreDraw() clamping next frame
        lastWindowSize = ImGui.GetWindowSize();
    }

    /// <summary>Whether any listed (non-private) member has a result in <paramref name="results"/>.</summary>
    private static bool HasMemberResults<T>(IReadOnlyList<PartyMemberInfo> members, ConcurrentDictionary<MemberKey, T?> results)
        where T : class
    {
        if (results.IsEmpty)
        {
            return false;
        }

        foreach (var member in members)
        {
            if (!member.IsPrivate && results.ContainsKey(KeyOf(member)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Advances the cross-fade from the "Resolving player names" button to the lookup buttons. It starts on the
    /// first frame after names finish resolving; while it runs the window keeps its width.
    /// </summary>
    private void UpdateLookupReveal()
    {
        var partyFinder = plugin.PartyFinderManager;
        var cfg = Plugin.Configuration;
        var now = ImGui.GetTime();
        if (partyFinder.HasPendingMembers
            || partyFinder.CurrentMembers.Count == 0 || (!cfg.EnableTomestoneIntegration && !cfg.EnableFFLogsIntegrationOverlay))
        {
            lookupRevealStart = null;
        }
        else if (drewResolvingButton)
        {
            lookupRevealStart = now;
        }

        lookupReveal = lookupRevealStart is { } start
            ? Math.Clamp((float)((now - start) / LookupRevealDuration), 0f, 1f)
            : 1f;
        if (lookupReveal < 1f)
        {
            ImGui.SetNextWindowSizeConstraints(new Vector2(lastWindowSize.X, 0f), new Vector2(lastWindowSize.X, float.MaxValue));
        }
    }

    /// <summary>
    /// The batch lookup buttons, one per enabled service. While player names are still resolving a single
    /// disabled "Resolving player names" button stands in for them, then cross-fades into them. A button is
    /// disabled while its lookup runs and once every member has its data; members whose FFLogs lookup failed
    /// count as missing, so the button re-enables for a retry.
    /// </summary>
    private void DrawLookupButtons(IReadOnlyList<PartyMemberInfo> members, Configuration cfg, bool resolving)
    {
        var resolvingLabel = Loc.T("Resolving player names");
        const FontAwesomeIcon resolvingIcon = FontAwesomeIcon.HourglassHalf;
        var showTomestone = cfg.EnableTomestoneIntegration;
        var showFFLogs = cfg.EnableFFLogsIntegrationOverlay;
        var tsToFetch = showTomestone && cfg.HasTomestoneKey() ? TsMembersToFetch(members) : [];
        var ffToFetch = showFFLogs && cfg.HasFFLogsCredentials() ? FfMembersToFetch(members, includeFailed: true) : [];
        var tomestone = OverlayWidgets.TomestoneLookupButton(cfg, tomestoneBatchInProgress, loaded: tsToFetch.Count == 0);
        var fflogs = OverlayWidgets.FFLogsLookupButton(cfg, fflogsBatchInProgress, loaded: ffToFetch.Count == 0);
        var tomestoneWidth = showTomestone ? M3Widgets.ButtonWidth(tomestone.Icon, tomestone.Label) : 0f;
        var fflogsWidth = showFFLogs ? M3Widgets.ButtonWidth(fflogs.Icon, fflogs.Label) : 0f;
        var gap = showTomestone && showFFLogs ? M3.Space2 : 0f;
        var servicesWidth = tomestoneWidth + gap + fflogsWidth;
        var resolvingWidth = M3Widgets.ButtonWidth(resolvingIcon, resolvingLabel);
        var rowWidth = MathF.Max(resolvingWidth, servicesWidth);
        var origin = ImGui.GetCursorScreenPos();
        var alpha = ImGui.GetStyle().Alpha;
        var reveal = resolving ? 0f : lookupReveal * lookupReveal * (3f - (2f * lookupReveal));
        var travel = 1f - ((1f - reveal) * (1f - reveal) * (1f - reveal));
        var transitioning = lookupReveal < 1f;

        if (reveal < 1f)
        {
            using var opacity = ImRaii.PushStyle(ImGuiStyleVar.Alpha, alpha * (1f - reveal));
            M3Widgets.Button("##resolving_names", resolvingLabel, M3ButtonStyle.Tonal, resolvingIcon, resolvingWidth, enabled: false);
        }

        if (reveal > 0f)
        {
            using var disabled = ImRaii.Disabled(transitioning);
            using var opacity = ImRaii.PushStyle(ImGuiStyleVar.Alpha, alpha * reveal);
            if (showTomestone && DrawServiceButton("##ts_all", tomestone, tomestoneWidth, 0f))
            {
                tomestoneBatchInProgress = true;
                _ = FetchTomestoneForAsync(tsToFetch);
            }

            if (showFFLogs && DrawServiceButton("##ff_all", fflogs, fflogsWidth, (tomestoneWidth + gap) * travel))
            {
                fflogsBatchInProgress = true;
                _ = FetchFFLogsForAsync(ffToFetch);
            }
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(rowWidth, M3Widgets.ButtonHeight));
        drewResolvingButton = resolving;

        bool DrawServiceButton(string id, OverlayWidgets.LookupButton button, float width, float offsetX)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(offsetX, 0f));
            return button.Draw(id, width, transitioning);
        }
    }

    private void DrawMemberRow(PartyMemberInfo member, int index, Configuration cfg, bool hasTomestone, bool hasFFLogs)
    {
        ImGui.TableNextRow();
        using var id = ImRaii.PushId(index);

        // Friends, free company and linkshell members: tinted row and name. Matched by ContentId, so it works
        // for private (hidden-plate) members too.
        var known = plugin.KnownPlayerService.GetSources(member.ContentId);
        Vector4? knownColor = known != KnownPlayerSource.None ? cfg.KnownPlayerHighlightColor : null;
        if (knownColor is { } tint)
        {
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.ColorConvertFloat4ToU32(tint with { W = 0.18f }));
        }

        // ── Column 0: Job icon + player name + badges ─────────────────────
        ImGui.TableSetColumnIndex(0);

        if (cfg.ShowPartyJobIcons && !string.IsNullOrWhiteSpace(member.JobAbbreviation))
        {
            OverlayWidgets.JobIcon(member.JobAbbreviation);
            ImGui.SameLine();
        }

        // Anonymized label used for members without a usable name and, unless the user opts in, for resolved
        // members too. The Private badge distinguishes private members, so their name never repeats "Private".
        var anonymousName = $"{Loc.T("Player")} {index + 1}";

        ImGui.AlignTextToFramePadding();
        switch (member.NameState)
        {
            case MemberNameState.Private:
                NameText(anonymousName, knownColor ?? OverlayWidgets.Muted, known);
                ImGui.SameLine();
                M3Badge.Draw(Loc.T("Private"), M3.Scheme.OnSurfaceVariant, Loc.T("Adventure plate is hidden or unavailable"));
                break;

            case MemberNameState.Unresolved:
                NameText(string.Format(Loc.T("Unresolved Player {0}"), index + 1), knownColor, known);
                break;

            case MemberNameState.Pending:
                NameText(anonymousName, knownColor, known);
                break;

            default:
                // Links to their FFLogs page; hovering shows the name's provenance and a click hint.
                OverlayWidgets.PlayerLink(
                    cfg.ShowResolvedPlayerNames ? $"{member.Name}@{member.World}" : anonymousName,
                    member, knownColor, isLink => DrawNameProvenanceTooltip(member, showClickHint: isLink));
                break;
        }

        if (plugin.BlacklistMonitor.IsBlacklisted(member.Name, member.World))
        {
            ImGui.SameLine();
            M3Badge.Draw("BL", M3.Scheme.Error, Loc.T("On your blacklist"));
        }

        // ── PlayerTrack provenance badge (full detail is on the name tooltip) ──
        if (member.FromPlayerTrack)
        {
            ImGui.SameLine();
            M3Badge.Draw("PT", M3.Scheme.Info);
            if (ImGui.IsItemHovered())
            {
                DrawNameProvenanceTooltip(member);
            }
        }

        // ── Column 1: Tomestone data ──────────────────────────────────────
        if (hasTomestone)
        {
            ImGui.TableNextColumn();
            if (member.IsPrivate)
            {
                PrivateCell();
            }
            else if (tomestoneInfoCache.TryGetValue(KeyOf(member), out var tomestone))
            {
                OverlayWidgets.TomestoneCell(tomestone);
            }
        }

        // ── Column 2: FFLogs data ─────────────────────────────────────────
        if (hasFFLogs)
        {
            ImGui.TableNextColumn();
            if (member.IsPrivate)
            {
                PrivateCell();
            }
            else if (fflogsEncounterCache.TryGetValue(KeyOf(member), out var fflogs))
            {
                OverlayWidgets.FFLogsCell(fflogs, member);
            }
        }
    }

    /// <summary>A name that isn't a link, with the known-player sources on hover.</summary>
    private static void NameText(string text, Vector4? color, KnownPlayerSource known)
    {
        ImGui.TextColored(color ?? M3.Scheme.OnSurface, text);
        if (known != KnownPlayerSource.None && ImGui.IsItemHovered())
        {
            M3Tooltip.Show(KnownSourcesText(known));
        }
    }

    /// <summary>A data cell for a private slot, which can never be looked up.</summary>
    private static void PrivateCell()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(OverlayWidgets.Muted, "-");
    }
}
