using PassportCheckerReborn.Players;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    /// <summary>Which known players the member info overlay highlights, and the highlight color.</summary>
    private void DrawKnownPlayersCard()
    {
        var cfg = Configuration;
        var known = plugin.KnownPlayerService;

        using var card = M3Card.Begin("overlays_known_players", "Known players", FontAwesomeIcon.UserCheck,
            subtitle: "Highlights players you know in the member info overlay.");

        string Remembered(KnownPlayerSource source) => string.Format(Loc.T("{0} remembered for this character"), known.Count(source));

        var friends = cfg.HighlightFriends;
        if (M3Widgets.RowSwitch("Friends", ref friends, Remembered(KnownPlayerSource.Friend)))
        {
            cfg.HighlightFriends = friends;
            cfg.Save();
        }

        var freeCompany = cfg.HighlightFreeCompanyMembers;
        if (M3Widgets.RowSwitch("Free company members", ref freeCompany, Remembered(KnownPlayerSource.FreeCompany)))
        {
            cfg.HighlightFreeCompanyMembers = freeCompany;
            cfg.Save();
        }

        var linkshell = cfg.HighlightLinkshellMembers;
        if (M3Widgets.RowSwitch("Linkshell members", ref linkshell, Remembered(KnownPlayerSource.Linkshell)))
        {
            cfg.HighlightLinkshellMembers = linkshell;
            cfg.Save();
        }

        var crossWorld = cfg.HighlightCrossWorldLinkshellMembers;
        if (M3Widgets.RowSwitch("Cross-world linkshell members", ref crossWorld, Remembered(KnownPlayerSource.CrossWorldLinkshell)))
        {
            cfg.HighlightCrossWorldLinkshellMembers = crossWorld;
            cfg.Save();
        }

        var color = cfg.KnownPlayerHighlightColor;
        if (M3Widgets.RowColor("Highlight color###known_player_color", ref color, Configuration.DefaultKnownPlayerHighlightColor, alpha: false))
        {
            cfg.KnownPlayerHighlightColor = color with { W = 1f };
            savePending = true;
        }

        // Linkshell lists only ever grow (the game holds one shell at a time), so they can be reset here.
        if (M3Widgets.RowButton("Forget remembered linkshell members###known_ls_clear", "Clear",
                "Linkshell lists are added to as you view each shell, so people who left stay listed until cleared.",
                icon: FontAwesomeIcon.TrashAlt))
        {
            known.Clear(KnownPlayerSource.Linkshell);
            known.Clear(KnownPlayerSource.CrossWorldLinkshell);
        }

        StatusLine(FontAwesomeIcon.InfoCircle, Loc.T(
            "The game only loads these lists when you open their window (Friend List, Free Company, Linkshell, " +
            "Cross-world Linkshell). Open each once and they are remembered for this character."), Muted);
    }
}
