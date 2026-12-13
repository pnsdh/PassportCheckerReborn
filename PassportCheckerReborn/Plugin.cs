using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Integrations.PlayerTrack;
using PassportCheckerReborn.Integrations.Tomestone;
using PassportCheckerReborn.PartyFinder;
using PassportCheckerReborn.Players;
using PassportCheckerReborn.Tweaks;
using PassportCheckerReborn.Windows;
using System.Threading;
using System.Threading.Tasks;

namespace PassportCheckerReborn;

public sealed class Plugin : IAsyncDalamudPlugin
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

    // This build's own version (upstream reads it from the assembly); the release workflow reads the csproj's.
    internal const string Version = "7.5.9.1";

    private const string CommandName = "/pfchecker";
    private const string AltCommandName = "/pcr";
    private const string PartyListCommandName = "/pcrparty";

    private const string LogoResource = "PassportCheckerReborn.Resources.PCR_Icon.png";

    internal static Configuration Configuration { get; private set; } = null!;

    /// <summary>
    /// Whether the game is the Korean client. Dalamud's <see cref="ClientLanguage"/> enum has no
    /// Korean entry, so this is detected from game data (see <see cref="DetectKoreanClient"/>).
    /// Tomestone.gg has no Korean data, so its features are disabled when this is true.
    /// </summary>
    public static bool IsKoreanClient { get; private set; }

    public readonly WindowSystem WindowSystem = new("PassportCheckerReborn");
    private readonly WindowAppearanceStore windowAppearance = new();
    private bool windowAppearancePending;
    private bool uiFontsPreloaded;
    private SettingsWindow SettingsWindow { get; set; } = null!;
    private MemberInfoWindow MemberInfoWindow { get; set; } = null!;
    private PartyListWindow PartyListWindow { get; set; } = null!;
    private JobFilterWindow JobFilterWindow { get; set; } = null!;

    internal TomestoneService TomestoneService { get; private set; } = null!;
    internal FFLogsService FFLogsService { get; private set; } = null!;
    internal CidCache CidCache { get; private set; } = null!;
    internal BlacklistCache BlacklistCache { get; private set; } = null!;
    internal PlayerTrackService PlayerTrackService { get; private set; } = null!;

    internal LogMessageHook LogMessages { get; private set; } = null!;
    internal CharaCardRequester CharaCards { get; private set; } = null!;
    internal PartyMonitor PartyMonitor { get; private set; } = null!;
    internal BlacklistMonitor BlacklistMonitor { get; private set; } = null!;
    internal PartyFinderManager PartyFinderManager { get; private set; } = null!;
    internal KnownPlayerService KnownPlayerService { get; private set; } = null!;

    internal TimeSortTweak TimeSort { get; private set; } = null!;
    internal PageSizeTweak PageSize { get; private set; } = null!;
    internal AutoRefreshTweak AutoRefresh { get; private set; } = null!;
    internal JobFilterTweak JobFilter { get; private set; } = null!;
    internal KeepOpenTweak KeepOpen { get; private set; } = null!;
    internal RecruitmentMenuTweak RecruitmentMenu { get; private set; } = null!;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Migrate();
        Configuration.WindowOpacities = WindowAppearanceStore.NormalizeOpacities(Configuration.WindowOpacities);
        Configuration.WindowBlurs = WindowAppearanceStore.NormalizeBlurs(Configuration.WindowBlurs);

        M3.ElementBaseline = M3Appearance.StandardElementBaseline;
        M3.Initialize(PluginInterface, Configuration);

        // Text given to the library's widgets (rows, cards, buttons, tooltips) goes through our translation.
        M3Fork.Localize = Loc.T;

        M3Brand.Name = "Passport Checker Reborn";
        M3Brand.Version = Version;
        M3Brand.FallbackIcon = FontAwesomeIcon.Passport;
        M3Brand.LogoCornerFraction = 0.047f;
        M3Brand.SetLogoResource(typeof(Plugin).Assembly, LogoResource);

        TomestoneService = new TomestoneService();
        FFLogsService = new FFLogsService();
        CidCache = new CidCache();
        BlacklistCache = new BlacklistCache();
        PlayerTrackService = new PlayerTrackService();

        await Framework.RunOnFrameworkThread(() =>
        {
            // Detect the client and apply first-launch language / KR defaults (needs game data).
            IsKoreanClient = DetectKoreanClient();
            ApplyClientLanguageDefaults();
            Loc.Language = Configuration.Language;

            LogMessages = new LogMessageHook();
            CharaCards = new CharaCardRequester(this);
            PartyMonitor = new PartyMonitor(this);
            BlacklistMonitor = new BlacklistMonitor(this);
            PartyFinderManager = new PartyFinderManager(this);

            TimeSort = new TimeSortTweak();
            PageSize = new PageSizeTweak();
            AutoRefresh = new AutoRefreshTweak(this);
            JobFilter = new JobFilterTweak(this);
            KeepOpen = new KeepOpenTweak(this);
            KnownPlayerService = new KnownPlayerService(this);
            RecruitmentMenu = new RecruitmentMenuTweak();

            SettingsWindow = new SettingsWindow(this);
            MemberInfoWindow = new MemberInfoWindow(this);
            PartyListWindow = new PartyListWindow(this);
            JobFilterWindow = new JobFilterWindow(this);

            WindowSystem.AddWindow(SettingsWindow);
            WindowSystem.AddWindow(MemberInfoWindow);
            WindowSystem.AddWindow(PartyListWindow);
            WindowSystem.AddWindow(JobFilterWindow);

            CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = Loc.T("Open Passport Checker Reborn menu.")
            });
            CommandManager.AddHandler(AltCommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = Loc.T("Open Passport Checker Reborn menu.")
            });
            CommandManager.AddHandler(PartyListCommandName, new CommandInfo(OnPartyListCommand)
            {
                HelpMessage = Loc.T("Toggle the Party List Overlay on or off.")
            });

            PluginInterface.UiBuilder.Draw += ManageWindowStates;
            PluginInterface.UiBuilder.Draw += DrawWindows;
            PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

            // The main window IS the settings window, so wire the installer's config (gear) button to it too —
            // without this Dalamud reports "plugin does not register a config UI callback".
            PluginInterface.UiBuilder.OpenConfigUi += ToggleMainUi;
        });
    }

    public async ValueTask DisposeAsync()
    {
        await Framework.RunOnFrameworkThread(() =>
        {
            PluginInterface.UiBuilder.Draw -= ManageWindowStates;
            PluginInterface.UiBuilder.Draw -= DrawWindows;
            PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
            PluginInterface.UiBuilder.OpenConfigUi -= ToggleMainUi;

            if (windowAppearance.Sync(WindowSystem, Configuration.WindowOpacities, Configuration.WindowBlurs) || windowAppearancePending)
            {
                Configuration.Save();
            }

            WindowSystem.RemoveAllWindows();

            RecruitmentMenu?.Dispose();
            KeepOpen?.Dispose();
            JobFilter?.Dispose();
            AutoRefresh?.Dispose();
            PageSize?.Dispose();
            TimeSort?.Dispose();
            KnownPlayerService?.Dispose();
            PartyFinderManager?.Dispose();
            BlacklistMonitor?.Dispose();
            PartyMonitor?.Dispose();
            CharaCards?.Dispose();
            LogMessages?.Dispose();
            M3.Dispose();

            CommandManager.RemoveHandler(CommandName);
            CommandManager.RemoveHandler(AltCommandName);
            CommandManager.RemoveHandler(PartyListCommandName);
        });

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
        if (SettingsWindow is { IsOpen: true, IsMinimized: true })
        {
            SettingsWindow.Restore();
            return;
        }

        SettingsWindow.Toggle();
    }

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

    private void DrawWindows()
    {
        M3Appearance.ApplyDensity();
        M3.BeginFrame();

        // Hangul fonts take seconds to build; start them on the first frame so they're ready before a window opens.
        if (!uiFontsPreloaded)
        {
            uiFontsPreloaded = true;
            M3Fork.PreloadFonts();
        }

        if (windowAppearance.Sync(WindowSystem, Configuration.WindowOpacities, Configuration.WindowBlurs))
        {
            windowAppearancePending = true;
        }

        WindowSystem.Draw();
        if (windowAppearancePending && !ImGui.IsAnyItemActive())
        {
            windowAppearancePending = false;
            Configuration.Save();
        }
    }

    private void ManageWindowStates()
    {
        var cfg = Configuration;

        MemberInfoWindow.IsOpen = cfg.ShowMemberInfoOverlay && PartyFinderManager.IsDetailOpen;
        JobFilterWindow.IsOpen = cfg.EnableOneClickJobFilter && PartyFinderManager.IsListOpen;

        PartyListWindow.IsOpen = cfg.ShowPartyListOverlay
            && (cfg.EnableFFLogsIntegrationOverlay || cfg.EnableTomestoneIntegration)
            && PartyMonitor.IsInParty()
            && !(cfg.HidePartyListInDuty && Condition[ConditionFlag.BoundByDuty])
            && !(cfg.HidePartyListInCombat && Condition[ConditionFlag.InCombat]);
    }
}
