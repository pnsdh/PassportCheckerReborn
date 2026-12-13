using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using PassportCheckerReborn.Services;
using PassportCheckerReborn.Windows;
using System.Threading;
using System.Threading.Tasks;

namespace PassportCheckerReborn;

public sealed class PassportCheckerReborn : IAsyncDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IPartyFinderGui PartyFinderGui { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInteropProvider { get; private set; } = null!;

    internal const string Version = "7.5.8.2";

    private const string LogoResource = "PassportCheckerReborn.Resources.PCR_Icon.png";

    /// <summary>
    /// Whether the game is the Korean client. Dalamud's <see cref="ClientLanguage"/> enum has no
    /// Korean entry, so this is detected from game data (see <see cref="DetectKoreanClient"/>).
    /// Tomestone.gg has no Korean data, so its features are disabled when this is true.
    /// </summary>
    public static bool IsKoreanClient { get; private set; }

    private const string CommandName = "/pfchecker";
    public const string ALTCOMMAND = "/pcr";
    private const string PartyListCommandName = "/pcrparty";

    /// <summary>The loaded configuration, for code with no plugin instance to hand (such as the UI theme).</summary>
    internal static Configuration Config { get; private set; } = null!;

    public Configuration Configuration => Config;

    public readonly WindowSystem WindowSystem = new("PassportCheckerReborn");
    private readonly WindowAppearanceStore windowAppearance = new();
    private bool windowAppearancePending;
    private MainWindow MainWindow { get; set; } = null!;
    internal PFWindow PFWindow { get; set; } = null!;
    internal PartyListWindow PartyListWindow { get; set; } = null!;
    internal PFListFilterWindow PFListFilterWindow { get; set; } = null!;

    internal TomestoneService TomestoneService { get; private set; } = null!;
    internal FFLogsService FFLogsService { get; private set; } = null!;
    internal CidCache CidCache { get; private set; } = null!;
    internal BlacklistCache BlacklistCache { get; private set; } = null!;
    internal PlayerTrackService PlayerTrackService { get; private set; } = null!;
    internal PartyFinderManager PartyFinderManager { get; private set; } = null!;
    internal PartyFinderListTweaks PartyFinderListTweaks { get; private set; } = null!;
    internal KnownPlayerService KnownPlayerService { get; private set; } = null!;
    internal PartyListMonitorService PartyListMonitorService { get; private set; } = null!;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Migrate();
        Config.WindowOpacities = WindowAppearanceStore.NormalizeOpacities(Config.WindowOpacities);
        Config.WindowBlurs = WindowAppearanceStore.NormalizeBlurs(Config.WindowBlurs);
        Loc.Language = Configuration.Language;  // early; re-applied after client detection below

        // The UI library reads the accent color and the text/element/padding sizes from the configuration,
        // and its own built-in strings go through our translation. Upstream's baseline: controls at 75%.
        M3.ElementBaseline = M3Appearance.StandardElementBaseline;
        M3.Initialize(PluginInterface, Config);
        M3Fork.Localize = Loc.T;

        // The mark the settings window's bar, its folded pill and the navigation column draw.
        M3Brand.Name = "Passport Checker Reborn";
        M3Brand.Version = Version;
        M3Brand.FallbackIcon = FontAwesomeIcon.Passport;
        M3Brand.LogoCornerFraction = 0.047f;
        M3Brand.SetLogoResource(typeof(PassportCheckerReborn).Assembly, LogoResource);


        TomestoneService = new TomestoneService(this);
        FFLogsService = new FFLogsService(this);
        CidCache = new CidCache();
        BlacklistCache = new BlacklistCache();
        PlayerTrackService = new PlayerTrackService();
        PartyListMonitorService = new PartyListMonitorService(this);

        // Hook registration and addon event subscriptions must run on the main thread.
        await Framework.RunOnFrameworkThread(() =>
        {
            // Detect the client and apply first-launch language / KR defaults (needs game data).
            IsKoreanClient = DetectKoreanClient();
            ApplyClientLanguageDefaults();
            Loc.Language = Configuration.Language;

            PartyFinderManager = new PartyFinderManager(this);
            PartyFinderListTweaks = new PartyFinderListTweaks(this);
            KnownPlayerService = new KnownPlayerService(this);
            PFWindowManager.ApplySetting();

            MainWindow = new MainWindow(this);
            PFWindow = new PFWindow(this);
            PartyListWindow = new PartyListWindow(this);
            PFListFilterWindow = new PFListFilterWindow(this);

            WindowSystem.AddWindow(MainWindow);
            WindowSystem.AddWindow(PFWindow);
            WindowSystem.AddWindow(PartyListWindow);
            WindowSystem.AddWindow(PFListFilterWindow);

            CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = Loc.T("Open the settings window.")
            });
            CommandManager.AddHandler(ALTCOMMAND, new CommandInfo(OnCommand)
            {
                HelpMessage = Loc.T("Open the settings window.")
            });
            CommandManager.AddHandler(PartyListCommandName, new CommandInfo(OnPartyListCommand)
            {
                HelpMessage = Loc.T("Toggle the Party List Overlay on or off.")
            });

            // Register framework update for party list monitoring
            Framework.Update += PartyListMonitorService.OnFrameworkUpdate;

            // Before the windows, so every window this frame draws with the same sizes.
            PluginInterface.UiBuilder.Draw += BeginUiFrame;
            PluginInterface.UiBuilder.Draw += ManageWindowStates;
            PluginInterface.UiBuilder.Draw += DrawWindows;
            PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

            // The main window IS the settings window, so wire the installer's config (gear) button to it too —
            // without this Dalamud reports "plugin does not register a config UI callback".
            PluginInterface.UiBuilder.OpenConfigUi += ToggleMainUi;
        });

        Log.Information($"[PassportCheckerReborn] Plugin loaded.");
    }

    public async ValueTask DisposeAsync()
    {
        // Hook teardown and UI deregistration must run on the main thread.
        await Framework.RunOnFrameworkThread(() =>
        {
            // Unregister framework update for party list monitoring
            Framework.Update -= PartyListMonitorService.OnFrameworkUpdate;

            PluginInterface.UiBuilder.Draw -= BeginUiFrame;
            PluginInterface.UiBuilder.Draw -= ManageWindowStates;
            PluginInterface.UiBuilder.Draw -= DrawWindows;
            PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
            PluginInterface.UiBuilder.OpenConfigUi -= ToggleMainUi;

            // A window's opacity or blur changed in its last frames is kept.
            if (windowAppearance.Sync(WindowSystem, Config.WindowOpacities, Config.WindowBlurs) || windowAppearancePending)
            {
                Config.Save();
            }

            WindowSystem.RemoveAllWindows();

            MainWindow?.Dispose();
            PFWindow?.Dispose();
            PartyListWindow?.Dispose();

            PartyFinderListTweaks?.Dispose();
            KnownPlayerService?.Dispose();
            PartyFinderManager?.Dispose();

            // On the framework thread, where its detour runs, so the hook isn't torn down mid-call.
            PFWindowManager.Dispose();
            M3.Dispose();

            CommandManager.RemoveHandler(CommandName);
            CommandManager.RemoveHandler(ALTCOMMAND);
            CommandManager.RemoveHandler(PartyListCommandName);
        });

        PartyListMonitorService?.Dispose();
        CidCache?.Dispose();
        BlacklistCache?.Dispose();
        PlayerTrackService?.Dispose();
        TomestoneService?.Dispose();
        FFLogsService?.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        ToggleMainUi();
    }

    private void OnPartyListCommand(string command, string args)
    {
        Configuration.ShowPartyListOverlay = !Configuration.ShowPartyListOverlay;
        Configuration.Save();
        ChatGui.Print($"[PassportChecker] {Loc.T(Configuration.ShowPartyListOverlay ? "Party List Overlay shown" : "Party List Overlay hidden")}.");
    }

    public void ToggleMainUi()
    {
        // Folded into its bar, the window is restored rather than closed.
        if (MainWindow is { IsOpen: true, IsMinimized: true })
        {
            MainWindow.Restore();
            return;
        }

        MainWindow.Toggle();
    }
    public void ToggleOverlay() => PFWindow.Toggle();

    /// <summary>
    /// Auto-detects the UI language from the client on first launch, and always keeps Tomestone
    /// disabled on the Korean client (Tomestone.gg has no Korean data).
    /// </summary>
    private void ApplyClientLanguageDefaults()
    {
        var changed = false;

        if (!Configuration.LanguageAutoDetected)
        {
            Configuration.Language = IsKoreanClient ? PluginLanguage.Korean : PluginLanguage.English;
            Configuration.LanguageAutoDetected = true;
            changed = true;
        }

        if (IsKoreanClient && Configuration.EnableTomestoneIntegration)
        {
            Configuration.EnableTomestoneIntegration = false;
            changed = true;
        }

        if (changed)
        {
            Configuration.Save();
        }
    }

    /// <summary>
    /// Returns <c>true</c> when running on the Korean client. Dalamud's <see cref="ClientLanguage"/>
    /// enum has no Korean value, so we detect it from game data: on the KR client the "English"
    /// Excel sheet actually returns Korean text, so Hangul in the English ContentFinderCondition
    /// names means this is the KR client.
    /// </summary>
    private static bool DetectKoreanClient()
    {
        try
        {
            var sheet = DataManager.GetExcelSheet<ContentFinderCondition>(ClientLanguage.English);
            var sampled = 0;
            foreach (var row in sheet)
            {
                var name = row.Name.ToString();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (ContainsHangul(name))
                {
                    return true;
                }

                if (++sampled >= 40)
                {
                    break;
                }
            }
        }
        catch (System.Exception ex)
        {
            Log.Warning(ex, "[PassportCheckerReborn] Failed to detect client language.");
        }

        return false;
    }

    private static bool ContainsHangul(string text)
    {
        foreach (var c in text)
        {
            if ((c >= '가' && c <= '힣')   // Hangul syllables
                || (c >= 'ᄀ' && c <= 'ᇿ') // Hangul Jamo
                || (c >= '㄰' && c <= '㆏')) // Hangul compatibility Jamo
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Draws the windows, keeping each window's opacity and blur in the configuration (as upstream).</summary>
    private void DrawWindows()
    {
        if (windowAppearance.Sync(WindowSystem, Config.WindowOpacities, Config.WindowBlurs))
        {
            windowAppearancePending = true;
        }

        WindowSystem.Draw();

        // Saved once the slider is let go, not every frame while it's dragged.
        if (windowAppearancePending && !ImGui.IsAnyItemActive())
        {
            windowAppearancePending = false;
            Config.Save();
        }
    }

    private bool uiFontsPreloaded;
    /// <summary>Runs every frame before the windows: lets the UI library pick up size changes.</summary>
    private void BeginUiFrame()
    {
        // Every M3Window (the settings window and the overlays) draws at this density.
        M3Appearance.ApplyDensity();
        M3.BeginFrame();

        // Hangul fonts take seconds to build; start them on the first frame so they're ready before a window opens.
        if (!uiFontsPreloaded)
        {
            uiFontsPreloaded = true;
            M3Fork.PreloadFonts();
        }
    }

    /// <summary>
    /// Runs every frame before WindowSystem.Draw to manage auto-open/close
    /// state for windows that depend on external conditions.
    /// </summary>
    private unsafe void ManageWindowStates()
    {
        // The job filter chip sits on the Party Finder list while the feature is on.
        PFListFilterWindow.IsOpen = Configuration.EnableOneClickJobFilter && PartyFinderManager.IsListOpen;

        // The member info overlay sits beside the PF detail pane while the feature is on. Decided every frame so
        // turning the setting on with a listing already open shows it at once, and anything that closed it
        // (Esc, a stale state) can't keep it hidden. IsDetailOpen only goes false after the deferred teardown,
        // so swapping listings doesn't flicker it.
        PFWindow.IsOpen = Configuration.ShowMemberInfoOverlay && PartyFinderManager.IsDetailOpen;

        // PartyListWindow: open when config enabled, and at least one integration enabled
        if (!Configuration.ShowPartyListOverlay
            || (!Configuration.EnableFFLogsIntegrationOverlay && !Configuration.EnableTomestoneIntegration))
        {
            PartyListWindow.IsOpen = false;
            return;
        }

        // Check if party has members via IPartyList (works for regular parties)
        var hasPartyMembers = PartyList.Length > 0;

        // Fallback: check InfoProxyCrossRealm for crossworld parties where IPartyList may be empty
        // (follows the same pattern as ReadyCheckHelper for detecting cross-realm parties)
        if (!hasPartyMembers)
        {
            try
            {
                var cwProxy = InfoProxyCrossRealm.Instance();
                if (cwProxy != null && cwProxy->IsInCrossRealmParty)
                {
                    hasPartyMembers = true;
                }
            }
            catch
            {
                // Ignore failures reading cross-realm state
            }
        }

        if (!hasPartyMembers)
        {
            PartyListWindow.IsOpen = false;
            return;
        }

        // Hide in duty and/or combat based on individual settings
        var hideNow = (Configuration.HidePartyListInDuty && Condition[ConditionFlag.BoundByDuty])
                   || (Configuration.HidePartyListInCombat && Condition[ConditionFlag.InCombat]);
        PartyListWindow.IsOpen = !hideNow;
    }
}
