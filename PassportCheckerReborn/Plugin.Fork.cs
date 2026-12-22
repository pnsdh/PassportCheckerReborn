using Dalamud.Game;
using Lumina.Excel.Sheets;
using PassportCheckerReborn.Config;
using PassportCheckerReborn.Integrations.PlayerTrack;
using PassportCheckerReborn.Players;
using System;

namespace PassportCheckerReborn;

// Fork: this build's own services, and what it does for the Korean client.
public sealed partial class Plugin
{
    private static readonly ConfigSetting<PluginLanguage> LanguageSetting = ConfigSchema.Get<PluginLanguage>(InterfaceConfig.Node, nameof(InterfaceConfig.Language));
    private static readonly ConfigSetting<bool> LanguageDetectedSetting = ConfigSchema.Get<bool>(InterfaceConfig.Node, nameof(InterfaceConfig.LanguageAutoDetected));
    private static readonly ConfigSetting<bool> TomestoneSetting = ConfigSchema.Get<bool>(TomestoneConfig.Node, nameof(TomestoneConfig.Enabled));

    /// <summary>
    /// Whether the game is the Korean client. Dalamud's <see cref="ClientLanguage"/> enum has no
    /// Korean entry, so this is detected from game data (see <see cref="DetectKoreanClient"/>).
    /// Tomestone.gg has no Korean data, so its features are disabled when this is true.
    /// </summary>
    public static bool IsKoreanClient { get; private set; }

    private bool uiFontsPreloaded;

    internal PlayerTrackService PlayerTrackService { get; private set; } = null!;
    internal KnownPlayerService KnownPlayerService { get; private set; } = null!;

    /// <summary>Hangul fonts take seconds to build; starting them on the first frame has them ready before a window opens.</summary>
    private void PreloadFonts()
    {
        if (!uiFontsPreloaded)
        {
            uiFontsPreloaded = true;
            M3Fork.PreloadFonts();
        }
    }

    /// <summary>
    /// Auto-detects the UI language from the client on first launch, and always keeps Tomestone
    /// disabled on the Korean client (Tomestone.gg has no Korean data). Needs game data.
    /// </summary>
    private static void ApplyClientLanguage()
    {
        IsKoreanClient = DetectKoreanClient();
        if (!Configuration.Interface.LanguageAutoDetected)
        {
            Settings.Set(LanguageSetting, IsKoreanClient ? PluginLanguage.Korean : PluginLanguage.English);
            Settings.Set(LanguageDetectedSetting, true);
        }

        if (IsKoreanClient && Configuration.Tomestone.Enabled)
        {
            Settings.Set(TomestoneSetting, false);
        }

        Loc.Language = Configuration.Interface.Language;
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
        catch (Exception ex)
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
}
