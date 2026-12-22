using PassportCheckerReborn.Config;
using PassportCheckerReborn.Players;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    /// <summary>Which known players the member info overlay highlights, and the highlight color.</summary>
    private M3SettingsGroup BuildKnownPlayersGroup()
    {
        var color = ConfigSchema.Get<Vector4>(KnownPlayersConfig.Node, nameof(KnownPlayersConfig.HighlightColor));
        return new M3SettingsGroup("known_players", "Known players", FontAwesomeIcon.UserCheck,
            "Highlights players you know in the member info overlay.",
            KnownPlayers(nameof(KnownPlayersConfig.Friends), KnownPlayerSource.Friend),
            KnownPlayers(nameof(KnownPlayersConfig.FreeCompany), KnownPlayerSource.FreeCompany),
            KnownPlayers(nameof(KnownPlayersConfig.Linkshell), KnownPlayerSource.Linkshell),
            KnownPlayers(nameof(KnownPlayersConfig.CrossWorldLinkshell), KnownPlayerSource.CrossWorldLinkshell),
            Entry(color, () => SettingRows.Color(color)),
            new M3SettingsEntry("Forget remembered linkshell members", DrawForgetLinkshells));
    }

    private M3SettingsEntry KnownPlayers(string key, KnownPlayerSource source)
    {
        var setting = ConfigSchema.Get<bool>(KnownPlayersConfig.Node, key);
        return Entry(setting, () => SettingRows.Switch(setting,
            Loc.F($"{plugin.KnownPlayerService.Count(source)} remembered for this character")));
    }

    private void DrawForgetLinkshells()
    {
        // Linkshell lists only ever grow (the game holds one shell at a time), so they can be reset here.
        if (M3Widgets.RowButton("Forget remembered linkshell members###known_ls_clear", "Clear",
                "Linkshell lists are added to as you view each shell, so people who left stay listed until cleared.",
                icon: FontAwesomeIcon.TrashAlt))
        {
            plugin.KnownPlayerService.Clear(KnownPlayerSource.Linkshell);
            plugin.KnownPlayerService.Clear(KnownPlayerSource.CrossWorldLinkshell);
        }

        StatusLine(FontAwesomeIcon.InfoCircle,
            "The game only loads these lists when you open their window (Friend List, Free Company, Linkshell, " +
            "Cross-world Linkshell). Open each once and they are remembered for this character.", M3.Scheme.OnSurfaceVariant);
    }
}
