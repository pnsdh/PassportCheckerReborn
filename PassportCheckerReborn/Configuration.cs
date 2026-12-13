using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace PassportCheckerReborn;

[Serializable]
public class Configuration : IPluginConfiguration, IM3Settings
{
    public static readonly Vector4 DefaultAccentColor = M3ColorMath.FromRgb(0x024A8A);

    private const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public bool ShowPartyJobIcons { get; set; } = true;
    public bool PreventAutoClosingOnPartyChanges2 { get; set; } = false;

    public bool EnableTrueTimeBasedSorting { get; set; } = false;
    public bool TimeSortNewestFirst { get; set; } = true;
    public bool ExpandListingsTo100PerPage { get; set; } = false;
    public bool EnableAutomaticRefresh { get; set; } = false;
    public int AutoRefreshIntervalSeconds { get; set; } = 30;
    public bool EnableOneClickJobFilter { get; set; } = false;
    public bool RightClickPlayerNameForRecruitment3 { get; set; } = false;

    public bool ShowMemberInfoOverlay { get; set; } = true;
    public bool OnlyShowOverlayForHighEndDuties { get; set; } = true;
    public bool ShowOverlayOnLeftSide { get; set; } = true;
    public bool ShowResolvedPlayerNames { get; set; } = false;
    public bool EnableFFLogsIntegrationOverlay { get; set; } = false;
    public bool EnableTomestoneIntegration { get; set; } = true;
    public bool ShowPartyListOverlay { get; set; } = false;
    public PartyListOverlayPosition PartyListOverlayPosition { get; set; } = PartyListOverlayPosition.Left;
    public bool HidePartyListInDuty { get; set; } = true;
    public bool HidePartyListInCombat { get; set; } = true;

    public bool EnableBlacklistFeature { get; set; } = true;

    public string TomestoneApiKey { get; set; } = string.Empty;

    public string FFLogsClientId { get; set; } = string.Empty;
    public string FFLogsClientSecret { get; set; } = string.Empty;

    public Vector4 UiAccentColor { get; set; } = DefaultAccentColor;

    /// <summary>Text size as a multiple of Dalamud's default font size; one of the Appearance page's fixed steps.</summary>
    public float UiTextScale { get; set; } = 1.1f;
    public float UiElementScale { get; set; } = 1f;
    public float UiPaddingScale { get; set; } = 1f;
    public float UiMotionScale { get; set; } = 1f;
    public bool UiCompactLayout { get; set; } = false;
    public bool UiInlineDescriptions { get; set; } = true;
    public bool UiIconSidebar { get; set; } = false;

    public Dictionary<string, float> WindowOpacities { get; set; } = [];

    public Dictionary<string, float> WindowBlurs { get; set; } = [];

    // ── This build's own settings ────────────────────────────────────────────

    /// <summary>
    /// When on, the party list overlay looks the party up by itself whenever the party or the selected duty
    /// changes. When off, it shows Tomestone / FFLogs lookup buttons under the duty picker instead, and looks
    /// the party up only when one is clicked (upstream's behaviour).
    /// </summary>
    public bool PartyListAutoLookup { get; set; } = true;

    /// <summary>When enabled, the PF member overlay looks up FFLogs data automatically once every
    /// member's name has been resolved, without needing to click the FFLogs button.</summary>
    public bool AutoFetchFFLogsWhenResolved { get; set; } = false;

    // Known players, highlighted in the member info overlay (in place of upstream's SpecialBorderColorForKnownPlayers).
    public static readonly Vector4 DefaultKnownPlayerHighlightColor = new(0.35f, 0.78f, 0.55f, 1f);
    public bool HighlightFriends { get; set; } = true;
    public bool HighlightFreeCompanyMembers { get; set; } = true;
    public bool HighlightLinkshellMembers { get; set; } = true;
    public bool HighlightCrossWorldLinkshellMembers { get; set; } = true;
    public Vector4 KnownPlayerHighlightColor { get; set; } = DefaultKnownPlayerHighlightColor;

    /// <summary>
    /// When enabled, party-member names that can't be resolved from PF packets/cache
    /// are looked up in the PlayerTrack plugin's local database (read-only).
    /// Safely no-ops if PlayerTrack is not installed / its database is missing.
    /// </summary>
    public bool EnablePlayerTrackIntegration { get; set; } = true;

    /// <summary>
    /// Whether to try the adventure plate (CharaCard) or PlayerTrack first when
    /// resolving unresolved members. See <see cref="PlayerTrackResolutionPriority"/>.
    /// </summary>
    public PlayerTrackResolutionPriority PlayerTrackPriority { get; set; } = PlayerTrackResolutionPriority.CharaCardFirst;

    /// <summary>
    /// When a cached name is old, quietly re-checks it against the player's adventure plate
    /// (CharaCard). Throttled so each stale name is retried at most once per cooldown period,
    /// even on failure. Keeps cached names fresh and records renames into the name history.
    /// </summary>
    public bool EnableStaleNameReverification { get; set; } = true;

    /// <summary>A cached name older than this many days is eligible for re-verification.</summary>
    public int StaleNameThresholdDays { get; set; } = 14;

    /// <summary>Minimum hours between re-verification attempts for the same stale name.</summary>
    public int ReverifyCooldownHours { get; set; } = 24;

    /// <summary>
    /// Minimum hours between adventure-plate lookups for a player whose plate is hidden (a
    /// "Private" player). Prevents re-sending a doomed CharaCard request every time you open
    /// their listing, while still eventually noticing if they make their plate public.
    /// </summary>
    public int PrivatePlayerReverifyCooldownHours { get; set; } = 6;

    /// <summary>UI display language.</summary>
    public PluginLanguage Language { get; set; } = PluginLanguage.English;

    /// <summary>Set once after the UI language has been auto-detected from the game client on first
    /// launch. Prevents auto-detection from overriding the user's manual choice thereafter.</summary>
    public bool LanguageAutoDetected { get; set; } = false;

    bool IM3Settings.UiDescriptionTooltips => !UiInlineDescriptions;

    public void Migrate()
    {
        if (Version >= CurrentVersion)
        {
            return;
        }

        if (UiAccentColor == M3.DefaultSeed)
        {
            UiAccentColor = DefaultAccentColor;
        }

        Version = CurrentVersion;
        Save();
    }

    public bool HasFFLogsCredentials()
    {
        return !string.IsNullOrEmpty(FFLogsClientId) && !string.IsNullOrEmpty(FFLogsClientSecret);
    }

    public bool HasTomestoneKey()
    {
        return !string.IsNullOrEmpty(TomestoneApiKey);
    }

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
