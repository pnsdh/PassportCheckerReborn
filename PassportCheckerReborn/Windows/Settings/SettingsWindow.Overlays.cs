using Dalamud.Interface.Utility.Raii;
using PassportCheckerReborn.Config;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.PartyFinder;
using PassportCheckerReborn.Players;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private static readonly M3Segment[] OverlaySideSegments =
    [
        new("Left", FontAwesomeIcon.ArrowLeft),
        new("Right", FontAwesomeIcon.ArrowRight),
    ];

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

    private M3SettingsPage BuildOverlaysPage()
    {
        var side = Overlay<bool>(nameof(OverlayConfig.OnLeftSide));
        var position = PartyList<PartyListOverlayPosition>(nameof(PartyListConfig.Position));
        return new M3SettingsPage("overlays", "Overlays", FontAwesomeIcon.LayerGroup, "What the member info and party list overlays show",
            new M3SettingsGroup("member_info", "Member info overlay", FontAwesomeIcon.Users, "Appears beside a Party Finder listing's details.",
                Nested(Toggle(Overlay<bool>(nameof(OverlayConfig.ShowMemberInfo))),
                    Toggle(Overlay<bool>(nameof(OverlayConfig.HighEndOnly))),
                    Entry(side, () => SettingRows.Segmented(side, OverlaySideSegments)),
                    Toggle(Overlay<bool>(nameof(OverlayConfig.ShowResolvedNames))))),
            BuildKnownPlayersGroup(), // Fork
            BuildNameFreshnessGroup(), // Fork
            new M3SettingsGroup("party_list", "Party list overlay", FontAwesomeIcon.UserFriends,
                "FFLogs and Tomestone data for your current party, next to the party list. Includes a duty picker for encounter-specific lookups.",
                Nested(Toggle(PartyList<bool>(nameof(PartyListConfig.Show))),
                    Entry(position, () => SettingRows.Combo(position)),
                    Toggle(PartyList<bool>(nameof(PartyListConfig.AutoLookup))), // Fork
                    Toggle(PartyList<bool>(nameof(PartyListConfig.HideInDuty))),
                    Toggle(PartyList<bool>(nameof(PartyListConfig.HideInCombat))))),
            new M3SettingsGroup("preview", "Preview", FontAwesomeIcon.Eye, "Sample players and lookup results.",
                new M3SettingsEntry("Preview member info party list overlay", DrawPreviewToggles)));
    }

    private void DrawOverlaysPage()
    {
        var cfg = Configuration;
        if (cfg.PartyList.Show && !cfg.FFLogs.Enabled && !cfg.Tomestone.Enabled)
        {
            M3Widgets.Banner("##party_list_needs_source",
                "The party list overlay stays hidden until FFLogs or Tomestone is turned on.",
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        overlaysPage.Draw();
    }

    private void DrawPreviewToggles()
    {
        var cfg = Configuration;
        var canPreviewPartyList = CanPreviewPartyList(cfg);
        previewMemberInfo &= cfg.Overlays.ShowMemberInfo;
        previewPartyList &= canPreviewPartyList;
        M3Widgets.RowSwitch("Preview member info overlay", ref previewMemberInfo,
            cfg.Overlays.ShowMemberInfo ? null : "Turn on the member info overlay to preview it.", enabled: cfg.Overlays.ShowMemberInfo);
        M3Widgets.RowSwitch("Preview party list overlay", ref previewPartyList,
            canPreviewPartyList ? null : "Turn on the party list overlay and at least one integration to preview it.", enabled: canPreviewPartyList);
    }

    private static bool CanPreviewPartyList(Configuration cfg) => cfg.PartyList.Show
        && (cfg.Tomestone.Enabled || cfg.FFLogs.Enabled);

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
        var showMember = previewMemberInfo && cfg.Overlays.ShowMemberInfo;
        var showParty = previewPartyList && CanPreviewPartyList(cfg);
        if (!showMember && !showParty)
        {
            return;
        }

        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var viewport = ImGui.GetWindowViewport();
        var gap = M3.Space2;
        var memberSide = cfg.Overlays.OnLeftSide ? PartyListOverlayPosition.Left : PartyListOverlayPosition.Right;
        var partySide = cfg.PartyList.Position;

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
        var showTomestone = cfg.Tomestone.Enabled;
        var showFFLogs = cfg.FFLogs.Enabled;
        var hasTomestone = showTomestone && cfg.Tomestone.HasKey;
        var hasFFLogs = showFFLogs && cfg.FFLogs.HasCredentials;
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
                Vector4? knownColor = memberInfo && i == 0 && cfg.KnownPlayers.Friends ? cfg.KnownPlayers.HighlightColor : null;
                if (knownColor is { } tint)
                {
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.ColorConvertFloat4ToU32(tint with { W = 0.18f }));
                }

                ImGui.TableNextColumn();
                if (cfg.Overlays.ShowJobIcons)
                {
                    OverlayWidgets.JobIcon(member.JobAbbreviation);
                    ImGui.SameLine();
                }

                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(M3.TextColor(knownColor ?? M3.Scheme.OnSurface),
                    memberInfo && !cfg.Overlays.ShowResolvedNames ? $"{Loc.T("Player")} {i + 1}" : $"{member.Name}@{member.World}");
                if (memberInfo && member.FromPlayerTrack && cfg.PlayerTrack.Enabled)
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
        if ((showTomestone || showFFLogs) && (memberInfo || !cfg.PartyList.AutoLookup))
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            OverlayWidgets.LookupButtons(cfg);
        }
    }
}
