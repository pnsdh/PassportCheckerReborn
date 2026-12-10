using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using PassportCheckerReborn.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Windows;

public partial class MainWindow : M3FoldWindow, IDisposable
{
    private enum Page
    {
        General,
        Overlays,
        FFLogs,
        Tomestone,
        PlayerTrack,
        Appearance,
        About,
    }

    private const string KofiUrl = "https://ko-fi.com/ltscombatreborn";
    private const string RepoUrl = "https://github.com/pnsdh/PassportCheckerReborn";
    private const string DiscordUrl = "https://discord.gg/R75tq68bA9";
    private const string FFLogsClientsUrl = "https://www.fflogs.com/api/clients/";
    private const string FFLogsExampleClientName = "PassportCheckerReborn";
    private const string FFLogsExampleRedirectUrl = "https://example.com/";
    private const string TomestoneAccountUrl = "https://tomestone.gg/profile/account";
    private const string CidClearPopupId = "###cid_clear_confirm";

    private const string BrandName = "Passport Checker";
    private const float BrandLogoSize = 40f;

    /// <summary>Content width (unscaled) below which the navigation drawer collapses to an icon rail.</summary>
    private const float DrawerLayoutWidth = 600f;
    private const float DrawerMinWidth = 190f;
    private const float RailWidth = 84f;

    private static readonly string[] OverlayPositionNames = Enum.GetNames<PartyListOverlayPosition>();

    /// <summary>The text size steps offered on the Appearance page, and the default among them.</summary>
    private static readonly float[] TextScaleSteps = [1.0f, 1.1f, 1.2f, 1.35f];
    private const float DefaultTextScale = 1.1f;

    private const float ScaleStep = 0.05f;
    private const float MotionStepPercent = 5f;

    // Upstream's presets (fab7161); names go through Loc.T when drawn.
    private static readonly (string Name, Vector4 Color)[] AccentPresets =
    [
        ("Blue (default)", Configuration.DefaultAccentColor),
        ("Ocean", M3ColorMath.FromRgb(0x2F6DB5)),
        ("Teal", M3ColorMath.FromRgb(0x00897B)),
        ("Forest", M3ColorMath.FromRgb(0x3E8E41)),
        ("Amber", M3ColorMath.FromRgb(0xC98A00)),
        ("Violet", M3ColorMath.FromRgb(0x7E57C2)),
        ("Crimson", M3.DefaultSeed),
    ];

    private readonly PassportCheckerReborn plugin;
    private readonly string version = typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "?";

    private Page page = Page.General;

    // Sliders and colour pickers change the config every frame while dragged, so their writes to
    // disk wait until the control is let go.
    private bool savePending;

    private string fflogsClientIdInput;
    private string fflogsClientSecretInput;
    private string fflogsTestMessage = string.Empty;
    private bool fflogsTestSucceeded;
    private bool fflogsTestInProgress;
    private bool fflogsGuideExpanded;
    private string tomestoneApiKeyInput;
    private bool tomestoneGuideExpanded;

    // FFLogs API usage display
    private string fflogsUsageText = string.Empty;
    private bool fflogsUsageInProgress;
    private bool fflogsUsageRequested;

    public MainWindow(PassportCheckerReborn plugin)
        : base("Passport Checker Reborn (Custom) – Settings###PassportCheckerRebornSettings", "PCR - Settings", DefaultSize, DefaultSizeConstraints)
    {
        this.plugin = plugin;

        // The window bar's options menu (and the Appearance page's Window card) offers these.
        AllowPinning = true;
        AllowClickthrough = true;

        fflogsClientIdInput = Configuration.FFLogsClientId;
        fflogsClientSecretInput = Configuration.FFLogsClientSecret;
        tomestoneApiKeyInput = Configuration.TomestoneApiKey;
    }

    private Configuration Configuration => plugin.Configuration;

    private static Vector4 Muted => M3.Alpha(M3.Scheme.OnSurfaceVariant, 0.9f);

    /// <summary>Horizontal padding inside <see cref="M3SettingRow"/>, used to line other content up with row text.</summary>
    private static float RowInset => M3Style.Spacing(12f, 8f);

    /// <summary>Tomestone.gg has no data for the Korean data centres, so its page is hidden on the KR client.</summary>
    private static bool TomestoneAvailable => !PassportCheckerReborn.IsKoreanClient;

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    public override void OnClose()
    {
        FlushSave();

        M3Motion.Reset();
        M3CardHost.Reset();

        // Closed while folded, the window next opens unfolded.
        base.OnClose();
    }

    protected override void DrawLast()
    {
        if (!ImGui.IsAnyItemActive())
        {
            FlushSave();
        }
    }

    private void FlushSave()
    {
        if (!savePending)
        {
            return;
        }

        Configuration.Save();
        savePending = false;
    }

    // Laid out at the window's open rect even while it folds, so the window shrinks over the page
    // rather than the page reflowing to fit it.
    protected override void DrawOpen()
    {
        // Body text follows the text size setting.
        using var bodyFont = ImRaii.PushFont(M3.Body);

        if (page == Page.Tomestone && !TomestoneAvailable)
        {
            page = Page.General;
        }

        var scale = M3.Scale;
        var available = ImGui.GetContentRegionAvail();
        var leftGap = M3Style.Spacing(8f, 6f);
        var rightGap = M3Style.Spacing(16f, 12f);
        var spacing = leftGap + rightGap;
        var items = BuildNavItems();
        var iconsOnly = Configuration.UiIconSidebar;
        var expanded = !iconsOnly && available.X >= DrawerLayoutWidth * scale;
        var navWidth = iconsOnly ? MathF.Min(IconStripWidth, available.X * 0.3f)
            : expanded ? MathF.Min(DrawerWidth(items), available.X * 0.4f)
            : MathF.Min(RailWidth * scale, available.X * 0.3f);

        var origin = ImGui.GetCursorScreenPos();
        var dividerX = origin.X + navWidth + leftGap;
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(dividerX, origin.Y),
            new Vector2(dividerX, origin.Y + available.Y),
            M3.U32(M3.Scheme.OutlineVariant, 0.45f), 1f * scale);

        DrawNavigation(items, navWidth, expanded, iconsOnly);
        ImGui.SameLine(0f, spacing);
        DrawBody();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Navigation
    // ─────────────────────────────────────────────────────────────────────────
    private static float IconStripWidth => MathF.Max(44f * M3.Scale, (UiBuilder.IconFont.FontSize * 1.25f) + (8f * M3.Scale));

    /// <summary>Wide enough for the longest page label (and its badge) and for the brand beside its logo.</summary>
    private static float DrawerWidth(List<M3NavItem> items)
    {
        var scale = M3.Scale;
        var label = 0f;
        foreach (var item in items)
        {
            var badge = item.Badge == null ? 0f : ImGui.CalcTextSize(item.Badge).X + (20f * scale);
            label = MathF.Max(label, ImGui.CalcTextSize(item.Label).X + badge);
        }

        var labelWidth = label + (44f * scale) + M3Style.Spacing(16f, 12f) + M3Style.Spacing(14f, 10f);
        var brandWidth = MeasureText(M3.TitleMedium, BrandName).X + ((BrandLogoSize + 26f) * scale);
        return MathF.Max(DrawerMinWidth * scale, MathF.Max(labelWidth, brandWidth));
    }

    private static Vector2 MeasureText(ImFontPtr font, string text)
    {
        using var pushed = ImRaii.PushFont(font);
        return ImGui.CalcTextSize(text);
    }

    private void DrawNavigation(List<M3NavItem> items, float width, bool expanded, bool iconsOnly)
    {
        using var child = ImRaii.Child("##pcr_nav", new Vector2(width, -1f), false, ImGuiWindowFlags.NoScrollbar | ClickthroughFlags);
        if (!child)
        {
            return;
        }

        DrawBrand(expanded);
        ImGui.Dummy(new Vector2(0f, M3.Space1));

        var clicked = M3Navigation.Draw("pcr_nav", items, expanded, iconsOnly);
        if (clicked != null && Enum.TryParse<Page>(clicked, out var target))
        {
            page = target;
        }

        if (expanded)
        {
            DrawVersionFooter();
        }
    }

    private List<M3NavItem> BuildNavItems()
    {
        var cfg = Configuration;
        var fflogsNeedsSetup = cfg.EnableFFLogsIntegrationOverlay && !HasFFLogsCredentials(cfg);
        var tomestoneNeedsSetup = cfg.EnableTomestoneIntegration && string.IsNullOrEmpty(cfg.TomestoneApiKey);

        var items = new List<M3NavItem>
        {
            new(nameof(Page.General), Loc.T("General"), FontAwesomeIcon.SlidersH, page == Page.General,
                Loc.T("Party Finder quality-of-life options")),
            new(nameof(Page.Overlays), Loc.T("Overlays"), FontAwesomeIcon.LayerGroup, page == Page.Overlays,
                Loc.T("Member info and party list overlays")),
            new(nameof(Page.FFLogs), "FFLogs", FontAwesomeIcon.ChartBar, page == Page.FFLogs,
                Loc.T("FFLogs integration and API client"), Badge: fflogsNeedsSetup ? "!" : null),
        };

        if (TomestoneAvailable)
        {
            items.Add(new(nameof(Page.Tomestone), "Tomestone", FontAwesomeIcon.Gem, page == Page.Tomestone,
                Loc.T("Tomestone.gg integration and API key"), Badge: tomestoneNeedsSetup ? "!" : null));
        }

        items.Add(new(nameof(Page.PlayerTrack), "PlayerTrack", FontAwesomeIcon.AddressBook, page == Page.PlayerTrack,
            Loc.T("Resolve hidden names from PlayerTrack"), SeparatorAfter: true));
        items.Add(new(nameof(Page.Appearance), Loc.T("Appearance"), FontAwesomeIcon.Palette, page == Page.Appearance,
            Loc.T("Language, accent color, sizes, spacing, animations and layout")));
        items.Add(new(nameof(Page.About), Loc.T("About"), FontAwesomeIcon.InfoCircle, page == Page.About,
            Loc.T("Commands, caches and links")));

        return items;
    }

    /// <summary>The plugin's mark at the top of the navigation column; a shortcut to the About page.</summary>
    private void DrawBrand(bool expanded)
    {
        var s = M3.Scheme;
        var scale = M3.Scale;
        var width = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var logoSize = MathF.Min(BrandLogoSize * scale, width);
        var height = logoSize + (8f * scale);

        // Upstream shows the version here; this build also says it's the Custom one.
        var gap = 1f * scale;
        var tagline = $"v{version} · CUSTOM";
        var nameHeight = 0f;
        var textHeight = 0f;
        if (expanded)
        {
            nameHeight = MeasureText(M3.TitleMedium, BrandName).Y;
            textHeight = nameHeight + gap + MeasureText(M3.LabelSmall, tagline).Y;
            height = MathF.Max(height, textHeight + (4f * scale));
        }

        var pressed = ImGui.InvisibleButton("##pcr_brand", new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var drawList = ImGui.GetWindowDrawList();

        if (hovered)
        {
            drawList.AddRectFilled(min, max, M3.U32(s.OnSurface, M3.StateHover), M3.ShapeMedium);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        M3Draw.FocusRing(min, max, M3.ShapeMedium);

        var logoX = expanded ? min.X + (8f * scale) : min.X + ((width - logoSize) * 0.5f);
        M3Brand.DrawLogo(drawList, new Vector2(logoX, min.Y + ((height - logoSize) * 0.5f)), logoSize);

        if (expanded)
        {
            var textX = logoX + logoSize + (10f * scale);
            var textWidth = MathF.Max(16f * scale, max.X - textX - (4f * scale));
            var textTop = min.Y + ((height - textHeight) * 0.5f);
            using (ImRaii.PushFont(M3.TitleMedium))
            {
                drawList.AddText(new Vector2(textX, textTop), M3.U32(s.OnSurface, 0.98f), M3Navigation.Truncate(BrandName, textWidth));
            }

            using (ImRaii.PushFont(M3.LabelSmall))
            {
                drawList.AddText(new Vector2(textX, textTop + nameHeight + gap), M3.U32(s.OnSurfaceVariant, 0.9f), M3Navigation.Truncate(tagline, textWidth));
            }
        }

        if (hovered)
        {
            M3Tooltip.Show(Loc.T("About Passport Checker Reborn"));
        }

        if (pressed)
        {
            page = Page.About;
        }
    }

    /// <summary>The installed version, pinned to the bottom of the navigation column.</summary>
    private void DrawVersionFooter()
    {
        var label = $"v{version}";
        var size = M3Widgets.PillSize(label, FontAwesomeIcon.CodeBranch);
        var bottom = ImGui.GetCursorPosY() + ImGui.GetContentRegionAvail().Y - size.Y;
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY() + M3.Space2, bottom));
        _ = M3Widgets.Pill("##pcr_version", label, M3.Scheme.OnSurfaceVariant, FontAwesomeIcon.CodeBranch, Loc.T("Installed version"));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Body
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawBody()
    {
        using var body = ImRaii.Child("##pcr_body", new Vector2(-1f, -1f), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ClickthroughFlags);
        if (!body)
        {
            return;
        }

        DrawTopAppBar();

        // One child per page, so each page keeps its own scroll position.
        using var content = ImRaii.Child($"##pcr_page_{page}", new Vector2(-1f, -1f), false, ClickthroughFlags);
        if (!content)
        {
            return;
        }

        switch (page)
        {
            case Page.General:
                DrawGeneralPage();
                break;
            case Page.Overlays:
                DrawOverlaysPage();
                break;
            case Page.FFLogs:
                DrawFFLogsPage();
                break;
            case Page.Tomestone:
                DrawTomestonePage();
                break;
            case Page.PlayerTrack:
                DrawPlayerTrackPage();
                break;
            case Page.Appearance:
                DrawAppearancePage();
                break;
            case Page.About:
                DrawAboutPage();
                break;
        }

        ImGui.Dummy(new Vector2(0f, M3.Space2));
    }

    private static (string Title, string Subtitle) PageHeading(Page page) => page switch
    {
        Page.General => (Loc.T("General"), Loc.T("Party Finder quality-of-life options")),
        Page.Overlays => (Loc.T("Overlays"), Loc.T("What the member info and party list overlays show")),
        Page.FFLogs => ("FFLogs", Loc.T("Clears and parses from FFLogs")),
        Page.Tomestone => ("Tomestone", Loc.T("Prog points and clears from Tomestone.gg")),
        Page.PlayerTrack => ("PlayerTrack", Loc.T("Resolve hidden names from PlayerTrack")),
        Page.Appearance => (Loc.T("Appearance"), Loc.T("Language, accent color, sizes, spacing, animations and layout")),
        _ => (Loc.T("About"), Loc.T("Commands, caches and links")),
    };

    /// <summary>The page title and subtitle above the scrolling content; the window's controls sit at its right.</summary>
    private void DrawTopAppBar()
    {
        var (title, subtitle) = PageHeading(page);
        using var bar = M3TopAppBar.Begin(title, subtitle, TotalWindowActionCount, Brand, showClose: ShowCloseButton,
            showPinned: IsPinned, showClickthrough: IsClickthrough, showMenu: ShowWindowOptionsMenu);
        SetActionBar(bar.ShownActions, bar.BarTop);
        HandleHeaderInteraction(bar.Min, bar.Max);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // General
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawGeneralPage()
    {
        var cfg = Configuration;

        using (M3Card.Begin("general_details", Loc.T("Listing details"), FontAwesomeIcon.AddressCard))
        {
            var jobIcons = cfg.ShowPartyJobIcons;
            if (SwitchRow(Loc.T("Show job icons"), Loc.T("Shows each player's job icon in the member info and party list overlays."), ref jobIcons))
            {
                cfg.ShowPartyJobIcons = jobIcons;
                cfg.Save();
            }

            var keepOpen = cfg.PreventAutoClosingOnPartyChanges2;
            if (SwitchRow(Loc.T("Keep the Party Finder window open when the party changes"),
                    WhenAvailable(Loc.T("Stops the Party Finder closing itself when your party changes, and reloads the listing you were viewing."),
                        PFWindowManager.Unavailable),
                    ref keepOpen, enabled: !PFWindowManager.Unavailable))
            {
                cfg.PreventAutoClosingOnPartyChanges2 = keepOpen;
                cfg.Save();
                PFWindowManager.ApplySetting();
            }
        }

        using (M3Card.Begin("general_listings", Loc.T("Listings"), FontAwesomeIcon.ListUl))
        {
            var tweaks = plugin.PartyFinderListTweaks;

            var sorting = cfg.EnableTrueTimeBasedSorting;
            if (SwitchRow(Loc.T("True time-based sorting"),
                    WhenAvailable(Loc.T("Orders each page by the time listings have left, instead of grouping them by duty."),
                        tweaks.SortingUnavailable),
                    ref sorting, enabled: !tweaks.SortingUnavailable))
            {
                cfg.EnableTrueTimeBasedSorting = sorting;
                cfg.Save();
                tweaks.ApplySorting();
                tweaks.RefreshListings();
            }

            if (cfg.EnableTrueTimeBasedSorting && !tweaks.SortingUnavailable)
            {
                using var group = M3SubGroup.Begin();
                M3Segment[] orders =
                [
                    new(Loc.T("Newest first"), FontAwesomeIcon.SortAmountDown),
                    new(Loc.T("Oldest first"), FontAwesomeIcon.SortAmountUp),
                ];
                var order = SegmentedRow(Loc.T("Order"), Loc.T("The Party Finder's own sort button flips it."),
                    "time_sort_order", orders, cfg.TimeSortNewestFirst ? 0 : 1);
                if (order >= 0)
                {
                    cfg.TimeSortNewestFirst = order == 0;
                    cfg.Save();
                    tweaks.RefreshListings();
                }
            }

            var expand = cfg.ExpandListingsTo100PerPage;
            if (SwitchRow(Loc.T("Show 100 listings per page"),
                    WhenAvailable(Loc.T("Asks the server for 100 listings at a time instead of 50."), tweaks.PageSizeUnavailable),
                    ref expand, enabled: !tweaks.PageSizeUnavailable))
            {
                cfg.ExpandListingsTo100PerPage = expand;
                cfg.Save();
                tweaks.ApplyPageSize();
                tweaks.RefreshListings();
            }

            var jobFilter = cfg.EnableOneClickJobFilter;
            if (SwitchRow(Loc.T("One-click job filter button"),
                    Loc.T("Adds a button above the Party Finder that hides high-end duty listings with no open slot for your current job."),
                    ref jobFilter))
            {
                cfg.EnableOneClickJobFilter = jobFilter;
                cfg.Save();

                // A filter left on would keep hiding listings with no button left to turn it off.
                if (!jobFilter && tweaks.JobFilterActive)
                {
                    tweaks.ToggleJobFilter();
                }
            }

            var autoRefresh = cfg.EnableAutomaticRefresh;
            if (SwitchRow(Loc.T("Refresh listings automatically"), Loc.T("Reloads the Party Finder list on a timer while you're browsing it."), ref autoRefresh))
            {
                cfg.EnableAutomaticRefresh = autoRefresh;
                cfg.Save();
            }

            if (cfg.EnableAutomaticRefresh)
            {
                using var group = M3SubGroup.Begin();
                var interval = cfg.AutoRefreshIntervalSeconds;
                if (SliderRow(Loc.T("Refresh interval"), null, ref interval, 10, 120, Loc.T(" s")))
                {
                    cfg.AutoRefreshIntervalSeconds = interval;
                    savePending = true;
                }
            }

            var rightClick = cfg.RightClickPlayerNameForRecruitment3;
            if (SwitchRow(Loc.T("Right-Click Player Name to View Their Recruitment"),
                    Loc.T("Adds a 'View Recruitment' option when you right-click a player. If they're hosting a Party Finder listing, it finds and opens it."),
                    ref rightClick))
            {
                cfg.RightClickPlayerNameForRecruitment3 = rightClick;
                cfg.Save();

                // Register/unregister the context-menu entry immediately so the toggle takes effect now.
                if (rightClick)
                {
                    plugin.PartyFinderManager.RegisterContextMenu();
                }
                else
                {
                    plugin.PartyFinderManager.UnregisterContextMenu();
                }
            }
        }

        using (M3Card.Begin("general_blacklist", Loc.T("Blacklist"), FontAwesomeIcon.UserSlash))
        {
            var blacklist = cfg.EnableBlacklistFeature;
            if (SwitchRow(Loc.T("Flag blacklisted players"), Loc.T("Marks players on your in-game blacklist with a BL tag in the member info overlay."), ref blacklist))
            {
                cfg.EnableBlacklistFeature = blacklist;
                cfg.Save();
            }

            if (ButtonRow(Loc.T("Refresh blacklist"), Loc.T("Re-reads the blacklist from the game and saves the result."),
                    "##blacklist_refresh", Loc.T("Refresh"), FontAwesomeIcon.Sync))
            {
                plugin.PartyFinderManager.ForceRefreshBlacklist();
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Overlays
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawOverlaysPage()
    {
        var cfg = Configuration;

        using (M3Card.Begin("overlays_member_info", Loc.T("Member info overlay"), FontAwesomeIcon.Users,
                   subtitle: Loc.T("Appears beside a Party Finder listing's details.")))
        {
            var show = cfg.ShowMemberInfoOverlay;
            if (SwitchRow(Loc.T("Show member info overlay"), null, ref show))
            {
                cfg.ShowMemberInfoOverlay = show;
                cfg.Save();
            }

            if (cfg.ShowMemberInfoOverlay)
            {
                using var group = M3SubGroup.Begin();

                var highEnd = cfg.OnlyShowOverlayForHighEndDuties;
                if (SwitchRow(Loc.T("High-end duties only"), Loc.T("Hides the overlay for listings that aren't high-end duties."), ref highEnd))
                {
                    cfg.OnlyShowOverlayForHighEndDuties = highEnd;
                    cfg.Save();
                }

                M3Segment[] sides =
                [
                    new(Loc.T("Left"), FontAwesomeIcon.ArrowLeft),
                    new(Loc.T("Right"), FontAwesomeIcon.ArrowRight),
                ];
                var side = SegmentedRow(Loc.T("Side"), Loc.T("Which side of the listing details the overlay sits on."),
                    "overlay_side", sides, cfg.ShowOverlayOnLeftSide ? 0 : 1);
                if (side >= 0)
                {
                    cfg.ShowOverlayOnLeftSide = side == 0;
                    cfg.Save();
                }

                var resolvedNames = cfg.ShowResolvedPlayerNames;
                if (SwitchRow(Loc.T("Show resolved player names"),
                        Loc.T("Shows Name@World once a player is resolved, instead of \"Player 1\"."), ref resolvedNames))
                {
                    cfg.ShowResolvedPlayerNames = resolvedNames;
                    cfg.Save();
                }
            }
        }

        DrawKnownPlayersCard();

        // Name freshness — re-verify stale cached names against the adventure plate. Independent of the
        // member overlay (it maintains the shared name cache), so it stays available regardless.
        using (M3Card.Begin("overlays_name_freshness", Loc.T("Name freshness"), FontAwesomeIcon.History,
                   subtitle: Loc.T("Keeps cached player names up to date.")))
        {
            var reverify = cfg.EnableStaleNameReverification;
            if (SwitchRow(Loc.T("Re-verify stale player names via adventure plate"),
                    Loc.T("When a cached name is older than the threshold below, quietly re-checks it against the player's adventure plate. Throttled by the cooldown so the same stale name isn't re-checked constantly; detected renames are recorded in the name history."),
                    ref reverify))
            {
                cfg.EnableStaleNameReverification = reverify;
                cfg.Save();
            }

            if (cfg.EnableStaleNameReverification)
            {
                using var group = M3SubGroup.Begin();

                var staleDays = cfg.StaleNameThresholdDays;
                if (SliderRow(Loc.T("Stale after"), null, ref staleDays, 1, 90, Loc.T(" days")))
                {
                    cfg.StaleNameThresholdDays = staleDays;
                    savePending = true;
                }

                var cooldownHours = cfg.ReverifyCooldownHours;
                if (SliderRow(Loc.T("Retry cooldown"), null, ref cooldownHours, 1, 168, Loc.T(" h")))
                {
                    cfg.ReverifyCooldownHours = cooldownHours;
                    savePending = true;
                }
            }

            var privateCd = cfg.PrivatePlayerReverifyCooldownHours;
            if (SliderRow(Loc.T("Re-check hidden (Private) players every"),
                    Loc.T("How often to re-attempt an adventure-plate lookup for players whose plate is hidden. Higher = fewer wasted requests, but slower to notice if they make their plate public."),
                    ref privateCd, 1, 72, Loc.T(" h")))
            {
                cfg.PrivatePlayerReverifyCooldownHours = privateCd;
                savePending = true;
            }
        }

        if (cfg.ShowPartyListOverlay && !cfg.EnableFFLogsIntegrationOverlay && !cfg.EnableTomestoneIntegration)
        {
            M3Widgets.Banner("##party_list_needs_source",
                Loc.T("The party list overlay stays hidden until FFLogs or Tomestone is turned on."),
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("overlays_party_list", Loc.T("Party list overlay"), FontAwesomeIcon.UserFriends,
                   subtitle: Loc.T("FFLogs and Tomestone data for your current party, next to the party list. Includes a duty picker for encounter-specific lookups.")))
        {
            var show = cfg.ShowPartyListOverlay;
            if (SwitchRow(Loc.T("Show party list overlay"), Loc.T("You can also toggle it with /pcrparty."), ref show))
            {
                cfg.ShowPartyListOverlay = show;
                cfg.Save();
            }

            if (cfg.ShowPartyListOverlay)
            {
                using var group = M3SubGroup.Begin();

                var positionNames = new string[OverlayPositionNames.Length];
                for (var i = 0; i < positionNames.Length; i++)
                {
                    positionNames[i] = Loc.T(OverlayPositionNames[i]);
                }

                var position = (int)cfg.PartyListOverlayPosition;
                if (ComboRow(Loc.T("Position"), Loc.T("Where the overlay sits relative to the party list. Unbound lets you drag it anywhere."),
                        "##party_list_position", ref position, positionNames))
                {
                    cfg.PartyListOverlayPosition = (PartyListOverlayPosition)position;
                    cfg.Save();
                }

                var hideInDuty = cfg.HidePartyListInDuty;
                if (SwitchRow(Loc.T("Hide in duties"), null, ref hideInDuty))
                {
                    cfg.HidePartyListInDuty = hideInDuty;
                    cfg.Save();
                }

                var hideInCombat = cfg.HidePartyListInCombat;
                if (SwitchRow(Loc.T("Hide in combat"), null, ref hideInCombat))
                {
                    cfg.HidePartyListInCombat = hideInCombat;
                    cfg.Save();
                }
            }
        }
    }

    /// <summary>Which known players the member info overlay highlights, and the highlight color.</summary>
    private void DrawKnownPlayersCard()
    {
        var cfg = Configuration;
        var known = plugin.KnownPlayerService;

        using var card = M3Card.Begin("overlays_known_players", Loc.T("Known players"), FontAwesomeIcon.UserCheck,
            subtitle: Loc.T("Highlights players you know in the member info overlay."));

        string Remembered(KnownPlayerSource source) => string.Format(Loc.T("{0} remembered for this character"), known.Count(source));

        var friends = cfg.HighlightFriends;
        if (SwitchRow(Loc.T("Friends"), Remembered(KnownPlayerSource.Friend), ref friends))
        {
            cfg.HighlightFriends = friends;
            cfg.Save();
        }

        var freeCompany = cfg.HighlightFreeCompanyMembers;
        if (SwitchRow(Loc.T("Free company members"), Remembered(KnownPlayerSource.FreeCompany), ref freeCompany))
        {
            cfg.HighlightFreeCompanyMembers = freeCompany;
            cfg.Save();
        }

        var linkshell = cfg.HighlightLinkshellMembers;
        if (SwitchRow(Loc.T("Linkshell members"), Remembered(KnownPlayerSource.Linkshell), ref linkshell))
        {
            cfg.HighlightLinkshellMembers = linkshell;
            cfg.Save();
        }

        var crossWorld = cfg.HighlightCrossWorldLinkshellMembers;
        if (SwitchRow(Loc.T("Cross-world linkshell members"), Remembered(KnownPlayerSource.CrossWorldLinkshell), ref crossWorld))
        {
            cfg.HighlightCrossWorldLinkshellMembers = crossWorld;
            cfg.Save();
        }

        var color = cfg.KnownPlayerHighlightColor;
        if (ColorRow(Loc.T("Highlight color"), "##known_player_color", ref color, Configuration.DefaultKnownPlayerHighlightColor))
        {
            cfg.KnownPlayerHighlightColor = color with { W = 1f };
            savePending = true;
        }

        // Linkshell lists only ever grow (the game holds one shell at a time), so they can be reset here.
        if (ButtonRow(Loc.T("Forget remembered linkshell members"),
                Loc.T("Linkshell lists are added to as you view each shell, so people who left stay listed until cleared."),
                "##known_ls_clear", Loc.T("Clear"), FontAwesomeIcon.TrashAlt))
        {
            known.Clear(KnownPlayerSource.Linkshell);
            known.Clear(KnownPlayerSource.CrossWorldLinkshell);
        }

        StatusLine(FontAwesomeIcon.InfoCircle, Loc.T(
            "The game only loads these lists when you open their window (Friend List, Free Company, Linkshell, " +
            "Cross-world Linkshell). Open each once and they are remembered for this character."), Muted);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // FFLogs
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawFFLogsPage()
    {
        var cfg = Configuration;
        var s = M3.Scheme;

        if (cfg.EnableFFLogsIntegrationOverlay && !HasFFLogsCredentials(cfg))
        {
            M3Widgets.Banner("##fflogs_missing", Loc.T("FFLogs is turned on, but no API client is saved yet. Add one below."),
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("fflogs_integration", Loc.T("Integration"), FontAwesomeIcon.ChartBar))
        {
            var enabled = cfg.EnableFFLogsIntegrationOverlay;
            if (SwitchRow(Loc.T("Show FFLogs data in overlays"),
                    Loc.T("Adds an FFLogs column with clears and parses to the member info and party list overlays."), ref enabled))
            {
                cfg.EnableFFLogsIntegrationOverlay = enabled;
                cfg.Save();
            }

            var autoFetch = cfg.AutoFetchFFLogsWhenResolved;
            if (SwitchRow(Loc.T("Automatically look up FFLogs data once all names are resolved"),
                    Loc.T("Runs a lookup automatically when every name resolves. Spends FFLogs API points (see below)."), ref autoFetch))
            {
                cfg.AutoFetchFFLogsWhenResolved = autoFetch;
                cfg.Save();
            }
        }

        using (M3Card.Begin("fflogs_client", Loc.T("API client"), FontAwesomeIcon.Key,
                   subtitle: Loc.T("Create a client on FFLogs, then paste its ID and secret here.")))
        {
            TextFieldRow(Loc.T("Client ID"), "##fflogs_client_id", Loc.T("Paste your client ID"), ref fflogsClientIdInput, 128);
            TextFieldRow(Loc.T("Client Secret"), "##fflogs_client_secret", Loc.T("Paste your client secret"), ref fflogsClientSecretInput, 128, password: true);

            var testing = fflogsTestInProgress;
            BeginActionRow();
            if (M3Widgets.Button("##fflogs_save", testing ? Loc.T("Testing…") : Loc.T("Save & test"), M3ButtonStyle.Filled,
                    testing ? FontAwesomeIcon.HourglassHalf : FontAwesomeIcon.Plug, enabled: !testing))
            {
                SaveAndTestFFLogsCredentials();
            }

            var dirty = fflogsClientIdInput != cfg.FFLogsClientId || fflogsClientSecretInput != cfg.FFLogsClientSecret;
            if (testing)
            {
                StatusLine(FontAwesomeIcon.HourglassHalf, Loc.T("Checking your credentials with FFLogs…"), Muted);
            }
            else if (dirty)
            {
                StatusLine(FontAwesomeIcon.PencilAlt, Loc.T("Unsaved changes."), s.Warning);
            }
            else if (!string.IsNullOrEmpty(fflogsTestMessage))
            {
                StatusLine(fflogsTestSucceeded ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.TimesCircle,
                    fflogsTestMessage, fflogsTestSucceeded ? s.Success : s.Error);
            }
        }

        if (HasFFLogsCredentials(cfg))
        {
            DrawFFLogsUsageCard();
        }

        using (var guide = M3ExpandableCard.Begin("fflogs_guide", Loc.T("How to get API credentials"), ref fflogsGuideExpanded,
                   FontAwesomeIcon.QuestionCircle))
        {
            if (guide.Expanded)
            {
                if (StepRow(1, Loc.T("Open the FFLogs API clients page."), "##fflogs_step_open", Loc.T("Open"), FontAwesomeIcon.ExternalLinkAlt))
                {
                    OpenUrl(FFLogsClientsUrl);
                }

                StepRow(2, Loc.T("Click \"Create Client\" in the top-right corner."));
                CopyStepRow(3, string.Format(Loc.T("Enter a client name, such as {0}."), FFLogsExampleClientName), "##fflogs_step_name", FFLogsExampleClientName);
                CopyStepRow(4, string.Format(Loc.T("Enter any redirect URL, such as {0}"), FFLogsExampleRedirectUrl), "##fflogs_step_redirect", FFLogsExampleRedirectUrl);
                StepRow(5, Loc.T("Leave \"Public Client\" unchecked."));
                StepRow(6, Loc.T("Copy the generated client ID and secret into the fields above."));
                StepRow(7, Loc.T("Click Save & test to check them."));
                StatusLine(FontAwesomeIcon.ShieldAlt, Loc.T("The client secret is only shown once. Keep it private."), s.Warning);
            }
        }
    }

    /// <summary>FFLogs API points spent this hour, shown once credentials are saved.</summary>
    private void DrawFFLogsUsageCard()
    {
        using var card = M3Card.Begin("fflogs_usage", Loc.T("API Usage"), FontAwesomeIcon.TachometerAlt);

        // Prefer the counters piggybacked onto recent FFLogs traffic; only spend a dedicated request to
        // seed the display when no query has carried them yet.
        var usage = plugin.FFLogsService.GetCachedRateLimit();
        var text = usage is { } u
            ? FormatFFLogsUsage(u.PointsSpentThisHour, u.LimitPerHour, u.PointsResetInSeconds)
            : fflogsUsageInProgress ? Loc.T("Checking…") : fflogsUsageText;

        if (usage is null && !fflogsUsageRequested && !fflogsUsageInProgress)
        {
            fflogsUsageRequested = true;
            fflogsUsageInProgress = true;
            _ = RefreshFFLogsUsageAsync();
        }

        if (ButtonRow(Loc.T("Points this hour"), text, "##fflogs_usage_refresh", Loc.T("Refresh"), FontAwesomeIcon.Sync))
        {
            fflogsUsageInProgress = true;
            _ = RefreshFFLogsUsageAsync();
        }
    }

    private void SaveAndTestFFLogsCredentials()
    {
        // Pasted keys often carry a stray space or newline, which fails the token request.
        fflogsClientIdInput = fflogsClientIdInput.Trim();
        fflogsClientSecretInput = fflogsClientSecretInput.Trim();
        Configuration.FFLogsClientId = fflogsClientIdInput;
        Configuration.FFLogsClientSecret = fflogsClientSecretInput;
        Configuration.Save();
        fflogsTestMessage = string.Empty;
        fflogsTestInProgress = true;
        fflogsUsageRequested = false;  // re-fetch usage with the new credentials

        _ = TestFFLogsCredentialsAsync().ContinueWith(
            t => PassportCheckerReborn.Log.Warning(t.Exception, "[PassportCheckerReborn] Unhandled error in credential test."),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task TestFFLogsCredentialsAsync()
    {
        try
        {
            var accepted = await plugin.FFLogsService.TestCredentialsAsync(
                Configuration.FFLogsClientId,
                Configuration.FFLogsClientSecret);

            // The outcome is written before the message: the UI only reads the outcome once a message exists.
            fflogsTestSucceeded = accepted;
            fflogsTestMessage = accepted ? Loc.T("FFLogs accepted these credentials.") : Loc.T("FFLogs rejected these credentials.");
        }
        catch (Exception ex)
        {
            fflogsTestSucceeded = false;
            fflogsTestMessage = string.Format(Loc.T("The test failed: {0}"), ex.Message);
            PassportCheckerReborn.Log.Warning(ex, "[PassportCheckerReborn] FFLogs credential test failed.");
        }
        finally
        {
            fflogsTestInProgress = false;
        }
    }

    private static string FormatFFLogsUsage(double spent, int limit, int resetSeconds)
        => string.Format(Loc.T("{0} / {1} points used this hour (resets in {2} min)"),
            spent.ToString("F0"), limit, Math.Max(0, resetSeconds / 60));

    private async Task RefreshFFLogsUsageAsync()
    {
        try
        {
            var rl = await plugin.FFLogsService.GetRateLimitAsync();
            fflogsUsageText = rl is { } r
                ? FormatFFLogsUsage(r.PointsSpentThisHour, r.LimitPerHour, r.PointsResetInSeconds)
                : Loc.T("Could not retrieve API usage.");
        }
        catch (Exception ex)
        {
            fflogsUsageText = Loc.T("Could not retrieve API usage.");
            PassportCheckerReborn.Log.Warning(ex, "[PassportCheckerReborn] FFLogs usage check failed.");
        }
        finally
        {
            fflogsUsageInProgress = false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Tomestone
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawTomestonePage()
    {
        var cfg = Configuration;
        var s = M3.Scheme;

        if (cfg.EnableTomestoneIntegration && string.IsNullOrEmpty(cfg.TomestoneApiKey))
        {
            M3Widgets.Banner("##tomestone_missing", Loc.T("Tomestone is turned on, but no API key is saved yet. Add one below."),
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("tomestone_integration", Loc.T("Integration"), FontAwesomeIcon.Gem))
        {
            var enabled = cfg.EnableTomestoneIntegration;
            if (SwitchRow(Loc.T("Show Tomestone data in overlays"),
                    Loc.T("Adds a Tomestone column with prog points and clears. In the member info overlay, click Tomestone to look up the listing's duty."),
                    ref enabled))
            {
                cfg.EnableTomestoneIntegration = enabled;
                cfg.Save();
            }
        }

        using (M3Card.Begin("tomestone_key", Loc.T("API access"), FontAwesomeIcon.Key,
                   subtitle: Loc.T("Your Tomestone.gg access token, sent with each lookup.")))
        {
            TextFieldRow(Loc.T("API key"), "##tomestone_api_key", Loc.T("Paste your access token"), ref tomestoneApiKeyInput, 256, password: true);

            BeginActionRow();
            if (M3Widgets.Button("##tomestone_save", Loc.T("Save"), M3ButtonStyle.Filled, FontAwesomeIcon.Save))
            {
                tomestoneApiKeyInput = tomestoneApiKeyInput.Trim();
                cfg.TomestoneApiKey = tomestoneApiKeyInput;
                cfg.Save();
            }

            if (tomestoneApiKeyInput != cfg.TomestoneApiKey)
            {
                StatusLine(FontAwesomeIcon.PencilAlt, Loc.T("Unsaved changes."), s.Warning);
            }
            else if (!string.IsNullOrEmpty(cfg.TomestoneApiKey))
            {
                StatusLine(FontAwesomeIcon.CheckCircle, Loc.T("API key saved."), s.Success);
            }
        }

        using (var guide = M3ExpandableCard.Begin("tomestone_guide", Loc.T("How to get an API key"), ref tomestoneGuideExpanded,
                   FontAwesomeIcon.QuestionCircle))
        {
            if (guide.Expanded)
            {
                if (StepRow(1, Loc.T("Open your Tomestone account settings."), "##tomestone_step_open", Loc.T("Open"), FontAwesomeIcon.ExternalLinkAlt))
                {
                    OpenUrl(TomestoneAccountUrl);
                }

                StepRow(2, Loc.T("Scroll down to the \"API access token\" section."));
                StepRow(3, Loc.T("Click \"Generate access token\"."));
                StepRow(4, Loc.T("Paste the token into the field above."));
                StepRow(5, Loc.T("Click Save."));
                StatusLine(FontAwesomeIcon.ShieldAlt, Loc.T("Keep your token private. It grants access to your Tomestone account data."), s.Warning);
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // PlayerTrack
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawPlayerTrackPage()
    {
        var cfg = Configuration;
        var s = M3.Scheme;
        var svc = plugin.PlayerTrackService;
        var (installed, loaded) = svc.GetPluginStatus();
        var dbExists = svc.DatabaseExists;

        if (!dbExists)
        {
            M3Widgets.Banner("##playertrack_no_db",
                Loc.T("Integration is inactive: the PlayerTrack database was not found.") + " " +
                Loc.T("Install and run PlayerTrack at least once so it builds its database, then reopen this window."),
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("playertrack_status", Loc.T("Status"), FontAwesomeIcon.Stethoscope,
                   subtitle: Loc.T(
                       "When enabled, party members whose name can't be read from Party Finder packets or the " +
                       "adventure plate are looked up in the PlayerTrack plugin's local database (read-only). " +
                       "This can recover names of players who hide their adventure plate, as long as you have " +
                       "encountered them before.")))
        {
            StatusRow(installed ? Loc.T("PlayerTrack plugin installed") : Loc.T("PlayerTrack plugin not found"),
                null, installed ? M3Severity.Success : M3Severity.Error);
            StatusRow(loaded ? Loc.T("PlayerTrack is loaded") : Loc.T("PlayerTrack not currently loaded"),
                null, loaded ? M3Severity.Success : M3Severity.Neutral);
            StatusRow(dbExists ? Loc.T("Database found") : Loc.T("Database not found"),
                dbExists ? svc.DatabasePath : null, dbExists ? M3Severity.Success : M3Severity.Error);
        }

        using (M3Card.Begin("playertrack_resolution", Loc.T("Name resolution"), FontAwesomeIcon.UserCheck))
        {
            var enabled = cfg.EnablePlayerTrackIntegration;
            if (SwitchRow(Loc.T("Enable PlayerTrack name resolution"),
                    Loc.T("Reads PlayerTrack's database (read-only) to resolve otherwise-unknown party member names."), ref enabled))
            {
                cfg.EnablePlayerTrackIntegration = enabled;
                cfg.Save();
            }

            if (cfg.EnablePlayerTrackIntegration)
            {
                using var group = M3SubGroup.Begin();

                M3Segment[] priorities =
                [
                    new(Loc.T("Adventure Plate first (freshest)"), FontAwesomeIcon.IdCard),
                    new(Loc.T("PlayerTrack first (fastest)"), FontAwesomeIcon.Bolt),
                ];
                var supporting = cfg.PlayerTrackPriority == PlayerTrackResolutionPriority.CharaCardFirst
                    ? Loc.T(
                        "Tries the live adventure plate first (most up-to-date name). " +
                        "If the plate is hidden or the lookup fails, falls back to PlayerTrack.")
                    : Loc.T(
                        "Uses PlayerTrack's stored name first (instant, no network request, works for hidden plates). " +
                        "Only queries the adventure plate when PlayerTrack has no record. " +
                        "Note: PlayerTrack data can be stale if the player has since renamed or transferred worlds.");
                var picked = SegmentedRow(Loc.T("Resolution priority:").TrimEnd(':'), supporting, "pt_priority", priorities,
                    (int)cfg.PlayerTrackPriority);
                if (picked >= 0)
                {
                    cfg.PlayerTrackPriority = (PlayerTrackResolutionPriority)picked;
                    cfg.Save();
                }
            }

            StatusLine(FontAwesomeIcon.InfoCircle, Loc.T(
                "Names resolved via PlayerTrack are marked with a PT tag in the overlay. Hover a member's " +
                "name (or the tag) to see the name's source, how old the cached data is, and any previous names."), Muted);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Appearance
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawAppearancePage()
    {
        var cfg = Configuration;

        using (M3Card.Begin("appearance_language", Loc.T("Language"), FontAwesomeIcon.Language))
        {
            var names = Enum.GetNames<PluginLanguage>();
            var display = new string[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                display[i] = Loc.T(names[i]);
            }

            var current = (int)cfg.Language;
            if (ComboRow(Loc.T("Language"), null, "##pcr_language", ref current, display))
            {
                cfg.Language = (PluginLanguage)current;
                Loc.Language = cfg.Language;
                cfg.Save();
            }
        }

        // One card, as upstream lays it out (fab7161); only the text size keeps its fixed steps.
        using (M3Card.Begin("appearance_theme", Loc.T("Theme"), FontAwesomeIcon.Palette,
                   subtitle: Loc.T("Applies to every Passport Checker Reborn window.")))
        {
            var presets = new M3ColorChoice[AccentPresets.Length];
            for (var i = 0; i < AccentPresets.Length; i++)
            {
                presets[i] = new(Loc.T(AccentPresets[i].Name), AccentPresets[i].Color);
            }

            var accent = cfg.UiAccentColor;
            if (M3Widgets.RowColorChoices(Loc.T("Accent color") + "###accent_color", ref accent, presets,
                    Loc.T("The whole color scheme is built from this one color. Pick a preset, or the last swatch for your own color.")))
            {
                cfg.UiAccentColor = accent with { W = 1f };
                savePending = true;
            }

            // Fixed steps rather than upstream's slider: every size is a separate font build with the full Hangul set.
            var selected = Array.FindIndex(TextScaleSteps, step => MathF.Abs(step - cfg.UiTextScale) < 0.01f);
            var segments = new M3Segment[TextScaleSteps.Length];
            for (var i = 0; i < TextScaleSteps.Length; i++)
            {
                segments[i] = new($"{TextScaleSteps[i]:0.0#}x");
            }

            var picked = SegmentedRow(Loc.T("Text size"), Loc.T("Scales the text, on top of Dalamud's own font size."),
                "text_scale", segments, selected);
            if (picked >= 0)
            {
                cfg.UiTextScale = TextScaleSteps[picked];
                cfg.Save();
            }

            // The UI library applies these between frames, not while a control is held.
            var elementScale = cfg.UiElementScale;
            if (M3Widgets.RowDragFloat(Loc.T("Control size") + "###element_scale", ref elementScale, 0.75f, 2f, "%.2fx",
                    Loc.T("Scales buttons, switches, fields and the other controls."), step: ScaleStep))
            {
                cfg.UiElementScale = MathF.Round(elementScale, 2);
                savePending = true;
            }

            var paddingScale = cfg.UiPaddingScale;
            if (M3Widgets.RowDragFloat(Loc.T("Spacing") + "###padding_scale", ref paddingScale, 0.5f, 2f, "%.2fx",
                    Loc.T("Scales the space around and between things, without resizing them."), step: ScaleStep))
            {
                cfg.UiPaddingScale = MathF.Round(paddingScale, 2);
                savePending = true;
            }

            var dalamudReducedMotion = PassportCheckerReborn.PluginInterface.UiBuilder.ShouldUseReducedMotion;
            var motionPercent = cfg.UiMotionScale * 100f;
            if (M3Widgets.RowDragFloat(Loc.T("Animation length") + "###motion_scale", ref motionPercent, 0f, 200f, "%.0f%%",
                    dalamudReducedMotion
                        ? Loc.T("Dalamud's Reduced Motion setting is active, so animations are currently off.")
                        : Loc.T("How long animations take, such as folding a window or opening a card. 0% turns them off."),
                    step: MotionStepPercent, enabled: !dalamudReducedMotion))
            {
                cfg.UiMotionScale = MathF.Round(motionPercent) / 100f;
                savePending = true;
            }

            var compactLayout = cfg.UiCompactLayout;
            if (M3Widgets.RowSwitch(Loc.T("Compact layout") + "###compact_layout", ref compactLayout,
                    Loc.T("Tighter padding and shorter rows, so more fits on screen.")))
            {
                cfg.UiCompactLayout = compactLayout;
                cfg.Save();
            }

            var inlineDescriptions = cfg.UiInlineDescriptions;
            if (M3Widgets.RowSwitch(Loc.T("Inline descriptions") + "###inline_descriptions", ref inlineDescriptions,
                    Loc.T("Show each setting's description under its name. Turn it off to show descriptions on hover instead.")))
            {
                cfg.UiInlineDescriptions = inlineDescriptions;
                cfg.Save();
            }

            var iconSidebar = cfg.UiIconSidebar;
            if (M3Widgets.RowSwitch(Loc.T("Icons-only sidebar") + "###icon_sidebar", ref iconSidebar,
                    Loc.T("Turn the sidebar into a narrow strip of icons. Hover an icon to see its name.")))
            {
                cfg.UiIconSidebar = iconSidebar;
                cfg.Save();
            }

            var isDefault = MathF.Abs(cfg.UiTextScale - DefaultTextScale) < 0.01f
                && cfg is { UiElementScale: 1f, UiPaddingScale: 1f, UiMotionScale: 1f };
            if (M3Widgets.Button("##appearance_reset_sizes", Loc.T("Reset sizes"), M3ButtonStyle.Text, FontAwesomeIcon.Undo, enabled: !isDefault))
            {
                cfg.UiTextScale = DefaultTextScale;
                cfg.UiElementScale = 1f;
                cfg.UiPaddingScale = 1f;
                cfg.UiMotionScale = 1f;
                cfg.Save();
            }
        }

        // The window's own options, as upstream added them (8f1fb3a); the window bar's options menu has them too.
        using (M3Card.Begin("appearance_window", Loc.T("Window"), FontAwesomeIcon.WindowMaximize, M3.Scheme.Secondary,
                   subtitle: Loc.T("Also available from the window options menu in the top-right bar.")))
        {
            var pinned = IsPinned;
            if (M3Widgets.RowSwitch(Loc.T("Pin window") + "###pin_window", ref pinned,
                    Loc.T("Locks the window in place and keeps Escape from closing it.")))
            {
                IsPinned = pinned;
            }

            var clickthrough = IsClickthrough;
            if (M3Widgets.RowSwitch(Loc.T("Clickthrough") + "###clickthrough", ref clickthrough,
                    Loc.T("Lets clicks pass through the window. Use the top-right toggle to turn it back off.")))
            {
                IsClickthrough = clickthrough;
            }

            var opacity = (WindowOpacity ?? 1f) * 100f;
            if (M3Widgets.RowDragFloat(Loc.T("Window opacity") + "###window_opacity", ref opacity, 10f, 100f, "%.0f%%",
                    Loc.T("Adjusts the transparency of the window and its contents."), step: 5f))
            {
                var normalized = MathF.Round(opacity) / 100f;
                WindowOpacity = normalized >= 0.995f ? null : normalized;
            }

            var blur = (BackgroundBlur ?? 0f) * 100f;
            if (M3Widgets.RowDragFloat(Loc.T("Background blur") + "###background_blur", ref blur, 0f, 100f, "%.0f%%",
                    Loc.T("Blurs the game world behind the window."), step: 5f))
            {
                var normalized = MathF.Round(blur) / 100f;
                BackgroundBlur = normalized <= 0.005f ? null : normalized;
            }

            var hasWindowOverrides = IsPinned || IsClickthrough || IsTopMost || BgAlpha.HasValue || WindowOpacity.HasValue || BackgroundBlur.HasValue;
            if (M3Widgets.Button("##appearance_reset_window", Loc.T("Reset window"), M3ButtonStyle.Text, FontAwesomeIcon.Undo, enabled: hasWindowOverrides))
            {
                IsPinned = false;
                IsClickthrough = false;
                IsTopMost = false;
                BgAlpha = null;
                WindowOpacity = null;
                BackgroundBlur = null;
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // About
    // ─────────────────────────────────────────────────────────────────────────
    private void DrawAboutPage()
    {
        var s = M3.Scheme;

        using (M3Card.Begin("about_hero", null, style: M3CardStyle.Elevated))
        {
            using (ImRaii.PushFont(M3.TitleLarge))
            using (ImRaii.PushColor(ImGuiCol.Text, s.Primary))
            {
                ImGui.TextWrapped(Loc.T("Passport Checker Reborn") + " (Custom)");
            }

            ImGui.Dummy(new Vector2(0f, M3.Space1));

            using (ImRaii.PushColor(ImGuiCol.Text, M3.Alpha(s.OnSurfaceVariant, 0.95f)))
            {
                ImGui.TextWrapped(Loc.T(
                    "Passport Checker Reborn is an open-source alternative to the PFFinder plugin. " +
                    "It shows a member-info overlay alongside party finder listings, integrates with " +
                    "Tomestone.gg and FFLogs for quick prog-point lookups, and offers quality-of-life improvements " +
                    "to the party finder UI."));
            }

            ImGui.Dummy(new Vector2(0f, M3.Space2));

            _ = M3Widgets.Pill("##about_version", $"v{version}", s.Primary, FontAwesomeIcon.CodeBranch);
            ImGui.SameLine(0f, M3.Space1);
            _ = M3Widgets.Pill("##about_author", "The Combat Reborn Team - LTS", s.Tertiary, FontAwesomeIcon.Users);

            ImGui.Dummy(new Vector2(0f, M3.Space2));

            // Wraps onto further lines when the card is too narrow for all three, as upstream lays them out.
            var flow = new M3Flow(M3.Space2, ImGui.GetContentRegionAvail().X - M3Card.RightInset);

            // Ko-fi goes to the upstream team (FFXIV-CombatReborn), not to this fork; the tooltip says so.
            var kofiLabel = Loc.T("Support the original developers on Ko-fi");
            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.MugHot, kofiLabel));
            if (M3Widgets.Button("##about_kofi", kofiLabel, M3ButtonStyle.Tonal, FontAwesomeIcon.MugHot,
                    tooltip: Loc.T("Goes to the original Passport Checker Reborn team (The Combat Reborn Team), not to the maintainer of this Custom version.")))
            {
                OpenUrl(KofiUrl);
            }

            // This Custom build's own contact, not upstream's Discord.
            var discordLabel = Loc.T("Contact (Discord)");
            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.Comments, discordLabel));
            if (M3Widgets.Button("##about_discord", discordLabel, M3ButtonStyle.Outlined, FontAwesomeIcon.Comments))
            {
                OpenUrl(DiscordUrl);
            }

            var repoLabel = Loc.T("Source code");
            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.CodeBranch, repoLabel));
            if (M3Widgets.Button("##about_repo", repoLabel, M3ButtonStyle.Outlined, FontAwesomeIcon.CodeBranch))
            {
                OpenUrl(RepoUrl);
            }
        }

        using (M3Card.Begin("about_commands", Loc.T("Commands"), FontAwesomeIcon.Terminal))
        {
            CommandRow("/pcr", Loc.T("Opens or closes this window. /pfchecker does the same."));
            CommandRow("/pcrparty", Loc.T("Shows or hides the party list overlay."));
        }

        using (M3Card.Begin("about_markers", Loc.T("Overlay markers"), FontAwesomeIcon.Tags))
        {
            BadgeRow(Loc.T("Known player"), Configuration.KnownPlayerHighlightColor,
                Loc.T("Friend, free company or linkshell member (the whole row is tinted)"), asText: true);
            BadgeRow("PT", s.Info, Loc.T("Name recovered from the PlayerTrack database"));
            BadgeRow("BL", s.Error, Loc.T("On your in-game blacklist"));
            BadgeRow(Loc.T("Private"), s.OnSurfaceVariant, Loc.T("Adventure plate is hidden"));
            BadgeRow(Loc.T("Lookup failed"), s.Error, Loc.T("FFLogs request failed — refresh to retry"), asText: true);
            BadgeRow(Loc.T("Not on FFLogs"), OverlayWidgets.Muted, Loc.T("FFLogs has no character with this name on this server"), asText: true);
            BadgeRow(Loc.T("Logs hidden"), OverlayWidgets.Muted, Loc.T("The character's FFLogs rankings are private"), asText: true);
        }

        using (M3Card.Begin("about_caches", Loc.T("Caches"), FontAwesomeIcon.Database))
        {
            // Resolved names are kept indefinitely by design, so guard the wipe behind SHIFT + a confirmation
            // dialog to make an accidental click impossible.
            var shiftHeld = ImGui.GetIO().KeyShift;
            if (CountButtonRow(Loc.T("Resolved players"), Loc.T("Content IDs already matched to a name and world."),
                    plugin.CidCache.Count, "##cid_clear", shiftHeld,
                    Loc.T(
                        "Deletes all stored Content ID → name/world mappings and their name history from disk. " +
                        "Names are re-learned as you encounter players again.\n" +
                        "Hold SHIFT and click to enable this button.")))
            {
                ImGui.OpenPopup(CidClearPopupId);
            }

            if (CountButtonRow(Loc.T("Blacklisted players"), Loc.T("Your in-game blacklist, as last read from the game."),
                    plugin.BlacklistCache.Count, "##blacklist_clear", true,
                    Loc.T("Clears the persisted blacklist cache, then re-reads from the game.")))
            {
                plugin.BlacklistCache.Clear();
                plugin.PartyFinderManager.ForceRefreshBlacklist();
            }

            DrawCidClearConfirmPopup();
        }
    }

    /// <summary>Confirmation modal for wiping the resolved-name (CID) cache. Opened from the About page.</summary>
    private void DrawCidClearConfirmPopup()
    {
        var center = ImGui.GetMainViewport().GetCenter();
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

        if (!ImGui.BeginPopupModal(Loc.T("Clear cached names?") + CidClearPopupId, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.TextUnformatted(string.Format(
            Loc.T("This permanently deletes all {0} stored names and their history. This cannot be undone."),
            plugin.CidCache.Count));
        ImGui.Dummy(new Vector2(0f, M3.Space2));

        var width = 120f * M3.Scale;
        if (M3Widgets.Button("##cid_clear_confirm", Loc.T("Delete"), M3ButtonStyle.Danger, FontAwesomeIcon.TrashAlt, width))
        {
            plugin.CidCache.Clear();
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine(0f, M3.Space2);
        if (M3Widgets.Button("##cid_clear_cancel", Loc.T("Cancel"), M3ButtonStyle.Outlined, width: width))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Row helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static bool SwitchRow(string label, string? supporting, ref bool value, bool enabled = true)
    {
        return M3Widgets.RowSwitch($"{label}###{label}_switch", ref value, supporting, enabled);
    }

    /// <summary>A whole-number setting, dragged or typed, with its unit after the value.</summary>
    private static bool SliderRow(string label, string? supporting, ref int value, int min, int max, string suffix)
    {
        float dragged = value;
        var changed = M3Widgets.RowDragFloat($"{label}###{label}_slider", ref dragged, min, max,
            "%.0f" + suffix.Replace("%", "%%"), supporting, step: 1f);
        value = Math.Clamp((int)MathF.Round(dragged), min, max);
        return changed;
    }

    private static bool ComboRow(string label, string? supporting, string id, ref int index, IReadOnlyList<string> items)
    {
        return M3Widgets.RowCombo($"{label}###{id.TrimStart('#')}", ref index, items, supporting);
    }

    /// <summary>Returns the index the user picked this frame, or -1 when the selection did not change.</summary>
    private static int SegmentedRow(string label, string? supporting, string id, M3Segment[] segments, int selectedIndex)
    {
        var index = selectedIndex;
        return M3Widgets.RowSegmented($"{label}###{id}", ref index, segments, supporting) ? index : -1;
    }

    private static bool ColorRow(string label, string id, ref Vector4 color, Vector4? defaultColor = null)
    {
        return M3Widgets.RowColor($"{label}###{id.TrimStart('#')}", ref color, defaultColor, alpha: false);
    }

    private static bool ButtonRow(string label, string? supporting, string id, string buttonLabel, FontAwesomeIcon icon)
    {
        return M3Widgets.RowButton($"{label}###{id.TrimStart('#')}", buttonLabel, supporting, icon: icon);
    }

    /// <summary>A count with a trailing Clear button. Returns true when the (enabled) button was clicked.</summary>
    private static bool CountButtonRow(string label, string? supporting, int count, string id, bool enabled, string tooltip)
    {
        var s = M3.Scheme;
        var clearLabel = Loc.T("Clear");
        var countText = count.ToString();
        var countSize = ImGui.CalcTextSize(countText);
        var buttonWidth = M3Widgets.ButtonWidth(FontAwesomeIcon.TrashAlt, clearLabel);
        var controlSize = new Vector2(countSize.X + M3.Space3 + buttonWidth, M3Widgets.ButtonHeight);

        var row = M3SettingRow.Begin(label, supporting, controlSize);
        var origin = row.ControlPosition;

        ImGui.SetCursorScreenPos(origin + new Vector2(0f, (controlSize.Y - countSize.Y) * 0.5f));
        using (ImRaii.PushColor(ImGuiCol.Text, s.OnSurfaceVariant))
        {
            ImGui.TextUnformatted(countText);
        }

        ImGui.SetCursorScreenPos(origin + new Vector2(countSize.X + M3.Space3, 0f));
        var pressed = M3Widgets.Button(id, clearLabel, M3ButtonStyle.Danger, FontAwesomeIcon.TrashAlt, buttonWidth,
            enabled: enabled);

        // Shown while disabled too, since the tooltip is what explains how to enable it.
        M3Tooltip.Hovered(tooltip);

        M3SettingRow.End(row);
        return pressed && enabled;
    }

    private static void TextFieldRow(string label, string id, string hint, ref string value, int maxLength, bool password = false)
    {
        _ = M3Widgets.RowText($"{label}###{id.TrimStart('#')}", ref value, hint, maxLength: maxLength, password: password);
    }

    private static void TextRow(string label, string? supporting)
    {
        var row = M3SettingRow.Begin(label, supporting, Vector2.Zero);
        M3SettingRow.End(row);
    }

    /// <summary>A chat command in the monospace font; its description keeps the row's own font.</summary>
    private static void CommandRow(string command, string? supporting)
    {
        M3RowInfo row;
        using (ImRaii.PushFont(M3.Mono))
        {
            row = M3SettingRow.Begin(command, supporting, Vector2.Zero);
        }

        M3SettingRow.End(row);
    }

    /// <summary>A status line in a severity colour, with an optional muted detail line beneath.</summary>
    private static void StatusRow(string label, string? supporting, M3Severity severity)
    {
        var icon = severity switch
        {
            M3Severity.Success => FontAwesomeIcon.CheckCircle,
            M3Severity.Error => FontAwesomeIcon.TimesCircle,
            _ => FontAwesomeIcon.MinusCircle,
        };
        var color = severity == M3Severity.Neutral ? Muted : M3.Severity(severity);
        var row = M3SettingRow.Begin(label, supporting, Vector2.Zero, labelColor: color, leadingIcon: icon);
        M3SettingRow.End(row);
    }

    /// <summary>One overlay marker next to what it means: a badge, or plain coloured text when <paramref name="asText"/>.</summary>
    private static void BadgeRow(string badge, Vector4 accent, string meaning, bool asText = false)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + RowInset);
        if (asText)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(accent, badge);
        }
        else
        {
            M3Badge.Draw(badge, accent);
        }

        ImGui.SameLine(0f, M3.Space2);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(meaning);
    }

    /// <summary>One numbered instruction in a setup guide.</summary>
    private static void StepRow(int number, string text)
    {
        TextRow($"{number}.  {text}", null);
    }

    /// <summary>One numbered instruction with a trailing action button. Returns true when it was clicked.</summary>
    private static bool StepRow(int number, string text, string id, string action, FontAwesomeIcon icon)
    {
        return M3Widgets.RowButton($"{number}.  {text}###{id.TrimStart('#')}", action, icon: icon);
    }

    /// <summary>A guide step whose button copies an example value, confirming briefly once it has.</summary>
    private static void CopyStepRow(int number, string text, string id, string value)
    {
        _ = M3Widgets.RowCopy($"{number}.  {text}###{id.TrimStart('#')}", value);
    }

    /// <summary>Starts a line of buttons beneath setting rows, lined up with the rows' text.</summary>
    private static void BeginActionRow()
    {
        ImGui.Dummy(new Vector2(0f, M3.Space1));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + RowInset);
    }

    /// <summary>An icon and a wrapped line of text in one colour, lined up with the setting rows' text.</summary>
    private static void StatusLine(FontAwesomeIcon icon, string message, Vector4 color)
    {
        ImGui.Dummy(new Vector2(0f, M3.Space1));
        var start = ImGui.GetCursorScreenPos() + new Vector2(RowInset, 0f);
        var iconSize = M3Draw.MeasureIcon(icon);
        M3Draw.Icon(ImGui.GetWindowDrawList(), icon,
            new Vector2(start.X, start.Y + ((ImGui.GetTextLineHeight() - iconSize.Y) * 0.5f)), color);

        ImGui.SetCursorScreenPos(new Vector2(start.X + iconSize.X + M3.Space2, start.Y));
        using var textColor = ImRaii.PushColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(message);
    }

    /// <summary>A setting's description, replaced by a notice when a game update has broken the hook behind it.</summary>
    private static string WhenAvailable(string description, bool unavailable)
    {
        return unavailable
            ? Loc.T("Unavailable: a game update changed what this setting relies on. It will return once the plugin is updated.")
            : description;
    }

    private static bool HasFFLogsCredentials(Configuration cfg)
    {
        return !string.IsNullOrEmpty(cfg.FFLogsClientId) && !string.IsNullOrEmpty(cfg.FFLogsClientSecret);
    }

    private static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            PassportCheckerReborn.Log.Warning(ex, $"[PassportCheckerReborn] Failed to open URL {url}");
        }
    }
}
