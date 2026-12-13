using System;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private static readonly M3ColorChoice[] AccentPresets = M3Appearance.AccentPresets("Blue", Configuration.DefaultAccentColor);

    private void DrawAppearancePage()
    {
        // Fork: the UI language (English / Korean) comes first.
        DrawLanguageCard();

        if (M3Appearance.ThemeCard("Passport Checker Reborn", AccentPresets))
        {
            savePending = true;
        }

        _ = M3Appearance.WindowCard(this);
    }

    private void DrawLanguageCard()
    {
        var cfg = Configuration;
        using (M3Card.Begin("appearance_language", "Language", FontAwesomeIcon.Language))
        {
            // Combo items aren't translated by the library.
            var names = Enum.GetNames<PluginLanguage>();
            var display = new string[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                display[i] = Loc.T(names[i]);
            }

            var current = (int)cfg.Language;
            if (M3Widgets.RowCombo("Language###pcr_language", ref current, display))
            {
                cfg.Language = (PluginLanguage)current;
                Loc.Language = cfg.Language;
                cfg.Save();
            }
        }
    }
}
