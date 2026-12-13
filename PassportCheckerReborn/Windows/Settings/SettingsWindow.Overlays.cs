using Dalamud.Interface.Utility.Raii;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.PartyFinder;
using PassportCheckerReborn.Players;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    // The preview's duty: Futures Rewritten (Ultimate), named from game data so it reads in the client's language.
    private const uint PreviewDutyId = 1006;
    private const string PreviewDutyFallback = "Futures Rewritten (Ultimate)";

    // Sample results, one per sample member: a clear with a parse, and a wipe partway through.
    private static readonly (TomestoneCharacterInfo Tomestone, EncounterParseResult FFLogs)[] PreviewResults =
    [
        (new() { TotalClears = 6, CompletionWeek = "Week 4" }, new(true, true, 6, 91, null, null) { CurrentJobBestParse = 91 }),
        (new() { ProgPoint = "Phase 2", DisplayPercent = "35%" }, new(true, true, 0, null, 35, null) { ProgLastPhase = 2 }),
    ];

    private static string[]? previewDuties;

    private bool previewMemberInfo;
    private bool previewPartyList;
    private Vector2 memberPreviewSize = new(300f, 160f);
    private Vector2 partyPreviewSize = new(350f, 160f);

    private static string[] PreviewDuties => previewDuties ??= [PartyFinderManager.GetDutyName(PreviewDutyId) ?? PreviewDutyFallback];

    private void DrawOverlaysPage()
    {
        var cfg = Configuration;

        using (M3Card.Begin("overlays_member_info", "Member info overlay", FontAwesomeIcon.Users,
                   subtitle: "Appears beside a Party Finder listing's details."))
        {
            var show = cfg.ShowMemberInfoOverlay;
            if (M3Widgets.RowSwitch("Show member info overlay", ref show))
            {
                cfg.ShowMemberInfoOverlay = show;
                cfg.Save();
            }

            if (cfg.ShowMemberInfoOverlay)
            {
                using var group = M3SubGroup.Begin();

                var highEnd = cfg.OnlyShowOverlayForHighEndDuties;
                if (M3Widgets.RowSwitch("High-end duties only", ref highEnd, "Hides the overlay for listings that aren't high-end duties."))
                {
                    cfg.OnlyShowOverlayForHighEndDuties = highEnd;
                    cfg.Save();
                }

                // Segment labels aren't translated by the library, so they're built per frame in the UI language.
                M3Segment[] overlaySideSegments =
                [
                    new(Loc.T("Left"), FontAwesomeIcon.ArrowLeft),
                    new(Loc.T("Right"), FontAwesomeIcon.ArrowRight),
                ];
                var side = cfg.ShowOverlayOnLeftSide ? 0 : 1;
                if (M3Widgets.RowSegmented("Side###overlay_side", ref side, overlaySideSegments,
                        "Which side of the listing details the overlay sits on."))
                {
                    cfg.ShowOverlayOnLeftSide = side == 0;
                    cfg.Save();
                }

                var resolvedNames = cfg.ShowResolvedPlayerNames;
                if (M3Widgets.RowSwitch("Show resolved player names", ref resolvedNames,
                        "Shows Name@World once a player is resolved, instead of \"Player 1\"."))
                {
                    cfg.ShowResolvedPlayerNames = resolvedNames;
                    cfg.Save();
                }
            }
        }

        DrawKnownPlayersCard();

        DrawNameFreshnessCard();

        if (cfg.ShowPartyListOverlay && !cfg.EnableFFLogsIntegrationOverlay && !cfg.EnableTomestoneIntegration)
        {
            M3Widgets.Banner("##party_list_needs_source",
                "The party list overlay stays hidden until FFLogs or Tomestone is turned on.",
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("overlays_party_list", "Party list overlay", FontAwesomeIcon.UserFriends,
                   subtitle: "FFLogs and Tomestone data for your current party, next to the party list. Includes a duty picker for encounter-specific lookups."))
        {
            var show = cfg.ShowPartyListOverlay;
            if (M3Widgets.RowSwitch("Show party list overlay", ref show, "You can also toggle it with /pcrparty."))
            {
                cfg.ShowPartyListOverlay = show;
                cfg.Save();
            }

            if (cfg.ShowPartyListOverlay)
            {
                using var group = M3SubGroup.Begin();

                var position = cfg.PartyListOverlayPosition;
                if (M3Widgets.RowCombo("Position", ref position,
                        "Where the overlay sits relative to the party list. Unbound lets you drag it anywhere.",
                        static value => Loc.T(value.ToString())))
                {
                    cfg.PartyListOverlayPosition = position;
                    cfg.Save();
                }

                var autoLookup = cfg.PartyListAutoLookup;
                if (M3Widgets.RowSwitch("Look up automatically", ref autoLookup,
                        "Looks the party up whenever it or the selected duty changes. Turn it off to look up only with the buttons under the duty picker."))
                {
                    cfg.PartyListAutoLookup = autoLookup;
                    cfg.Save();
                }

                var hideInDuty = cfg.HidePartyListInDuty;
                if (M3Widgets.RowSwitch("Hide in duties", ref hideInDuty))
                {
                    cfg.HidePartyListInDuty = hideInDuty;
                    cfg.Save();
                }

                var hideInCombat = cfg.HidePartyListInCombat;
                if (M3Widgets.RowSwitch("Hide in combat", ref hideInCombat))
                {
                    cfg.HidePartyListInCombat = hideInCombat;
                    cfg.Save();
                }
            }
        }

        using var card = M3Card.Begin("overlays_preview", "Preview", FontAwesomeIcon.Eye, subtitle: "Sample players and lookup results.");
        var canPreviewPartyList = CanPreviewPartyList(cfg);
        previewMemberInfo &= cfg.ShowMemberInfoOverlay;
        previewPartyList &= canPreviewPartyList;
        M3Widgets.RowSwitch("Preview Member Info Overlay", ref previewMemberInfo,
            cfg.ShowMemberInfoOverlay ? null : "Turn on the Member Info Overlay to preview it.", enabled: cfg.ShowMemberInfoOverlay);
        M3Widgets.RowSwitch("Preview Party List Overlay", ref previewPartyList,
            canPreviewPartyList ? null : "Turn on the Party List Overlay and at least one integration to preview it.", enabled: canPreviewPartyList);
    }

    private static bool CanPreviewPartyList(Configuration cfg) => cfg.ShowPartyListOverlay
        && (cfg.EnableTomestoneIntegration || cfg.EnableFFLogsIntegrationOverlay);

    /// <summary>
    /// The sample members, built per frame so their names follow the UI language. The first is a friend (tinted
    /// in the member info overlay while friends are highlighted); the second's name came from PlayerTrack.
    /// </summary>
    private static PartyMemberInfo[] PreviewMembers()
    {
        var korean = Plugin.IsKoreanClient;
        return
        [
            new(Loc.T("Example Player"), korean ? "카벙클" : "Faerie", "PLD"),
            new(Loc.T("Sample Player"), korean ? "모그리" : "Siren", "WHM") { FromPlayerTrack = true },
        ];
    }

    private void DrawOverlayPreviews()
    {
        if (IsMinimized || !IsOpen)
        {
            return;
        }

        var cfg = Configuration;
        var showMember = previewMemberInfo && cfg.ShowMemberInfoOverlay;
        var showParty = previewPartyList && CanPreviewPartyList(cfg);
        if (!showMember && !showParty)
        {
            return;
        }

        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var viewport = ImGui.GetWindowViewport();
        var gap = M3.Space2;
        var memberSide = cfg.ShowOverlayOnLeftSide ? PartyListOverlayPosition.Left : PartyListOverlayPosition.Right;
        var partySide = cfg.PartyListOverlayPosition;

        Vector2 BesideSettings(PartyListOverlayPosition side, Vector2 size) => side switch
        {
            PartyListOverlayPosition.Left => new(min.X - size.X - gap, min.Y),
            PartyListOverlayPosition.Above => new(min.X, min.Y - size.Y - gap),
            PartyListOverlayPosition.Below => new(min.X, max.Y + gap),
            _ => new(max.X + gap, min.Y),
        };

        Vector2 ClampToViewport(Vector2 position, Vector2 size) => Vector2.Clamp(position, viewport.WorkPos,
            Vector2.Max(viewport.WorkPos, viewport.WorkPos + viewport.WorkSize - size));

        Vector2 PositionPreview(PartyListOverlayPosition side, Vector2 size)
        {
            var preferred = BesideSettings(side, size);
            var opposite = side switch
            {
                PartyListOverlayPosition.Left => PartyListOverlayPosition.Right,
                PartyListOverlayPosition.Above => PartyListOverlayPosition.Below,
                PartyListOverlayPosition.Below => PartyListOverlayPosition.Above,
                _ => PartyListOverlayPosition.Left,
            };
            var alternate = BesideSettings(opposite, size);
            var clamped = ClampToViewport(preferred, size);
            return clamped != preferred && ClampToViewport(alternate, size) == alternate ? alternate : clamped;
        }

        var members = PreviewMembers();
        var memberPosition = PositionPreview(memberSide, memberPreviewSize);
        if (showMember)
        {
            memberPreviewSize = DrawOverlayPreviewWindow("##PCRMemberInfoPreview", memberPosition, cfg, members, memberInfo: true);
        }

        if (showParty)
        {
            var partyPosition = PositionPreview(partySide, partyPreviewSize);
            if (showMember && partyPosition.X < memberPosition.X + memberPreviewSize.X && partyPosition.X + partyPreviewSize.X > memberPosition.X
                && partyPosition.Y < memberPosition.Y + memberPreviewSize.Y && partyPosition.Y + partyPreviewSize.Y > memberPosition.Y)
            {
                var belowMember = memberPosition.Y + memberPreviewSize.Y + gap;
                partyPosition.Y = belowMember + partyPreviewSize.Y <= viewport.WorkPos.Y + viewport.WorkSize.Y
                    ? belowMember : memberPosition.Y - partyPreviewSize.Y - gap;
                partyPosition = ClampToViewport(partyPosition, partyPreviewSize);
            }

            partyPreviewSize = DrawOverlayPreviewWindow("##PCRPartyListPreview", partyPosition, cfg, members, memberInfo: false);
        }
    }

    private static Vector2 DrawOverlayPreviewWindow(string id, Vector2 position, Configuration cfg, PartyMemberInfo[] members, bool memberInfo)
    {
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize;
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        var visible = ImGui.Begin(id, flags);
        try
        {
            if (visible)
            {
                DrawOverlayPreviewContents(cfg, members, memberInfo);
            }

            return ImGui.GetWindowSize();
        }
        finally
        {
            ImGui.End();
        }
    }

    private static void DrawOverlayPreviewContents(Configuration cfg, PartyMemberInfo[] members, bool memberInfo)
    {
        var showTomestone = cfg.EnableTomestoneIntegration;
        var showFFLogs = cfg.EnableFFLogsIntegrationOverlay;
        var hasTomestone = showTomestone && cfg.HasTomestoneKey();
        var hasFFLogs = showFFLogs && cfg.HasFFLogsCredentials();
        var dutyName = PreviewDuties[0];
        if (memberInfo)
        {
            OverlayWidgets.Header(Loc.T("Member Info"), dutyName);
        }
        else
        {
            using var disabledAlpha = ImRaii.PushStyle(ImGuiStyleVar.DisabledAlpha, 1f);
            using var disabled = ImRaii.Disabled(true);
            OverlayWidgets.PartyHeader(dutyName);
        }

        ImGui.Dummy(new Vector2(0f, M3.Space1));
        if (OverlayWidgets.BeginMemberTable("##preview_members", hasTomestone, hasFFLogs))
        {
            for (var i = 0; i < members.Length; i++)
            {
                var member = members[i];
                var (tomestone, fflogs) = PreviewResults[i];
                ImGui.TableNextRow();

                // As the member info overlay draws a known player: the row and name in the highlight colour.
                Vector4? knownColor = memberInfo && i == 0 && cfg.HighlightFriends ? cfg.KnownPlayerHighlightColor : null;
                if (knownColor is { } tint)
                {
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.ColorConvertFloat4ToU32(tint with { W = 0.18f }));
                }

                ImGui.TableNextColumn();
                if (cfg.ShowPartyJobIcons)
                {
                    OverlayWidgets.JobIcon(member.JobAbbreviation);
                    ImGui.SameLine();
                }

                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(knownColor ?? M3.Scheme.OnSurface,
                    memberInfo && !cfg.ShowResolvedPlayerNames ? $"{Loc.T("Player")} {i + 1}" : $"{member.Name}@{member.World}");
                if (memberInfo && member.FromPlayerTrack && cfg.EnablePlayerTrackIntegration)
                {
                    ImGui.SameLine();
                    M3Badge.Draw("PT", M3.Scheme.Info);
                }

                if (hasTomestone)
                {
                    ImGui.TableNextColumn();
                    OverlayWidgets.TomestoneCell(tomestone);
                }

                if (hasFFLogs)
                {
                    ImGui.TableNextColumn();
                    OverlayWidgets.FFLogsCell(fflogs, member);
                }
            }

            ImGui.EndTable();
        }

        using var footerAlpha = ImRaii.PushStyle(ImGuiStyleVar.DisabledAlpha, 1f);
        using var footer = ImRaii.Disabled(true);
        if (!memberInfo)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            var dutyIndex = 0;
            OverlayWidgets.DutySelector("##preview_duty", ref dutyIndex, PreviewDuties);
        }

        // The party list overlay has lookup buttons only when it doesn't look the party up by itself.
        if ((showTomestone || showFFLogs) && (memberInfo || !cfg.PartyListAutoLookup))
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            OverlayWidgets.LookupButtons(cfg);
        }
    }
}
