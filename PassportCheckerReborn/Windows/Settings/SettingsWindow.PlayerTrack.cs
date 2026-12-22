using PassportCheckerReborn.Config;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    // In the order of PlayerTrackResolutionPriority.
    private static readonly M3Segment[] PrioritySegments =
    [
        new("Adventure Plate first (freshest)", FontAwesomeIcon.IdCard),
        new("PlayerTrack first (fastest)", FontAwesomeIcon.Bolt),
    ];

    private M3SettingsPage BuildPlayerTrackPage()
    {
        var priority = ConfigSchema.Get<PlayerTrackResolutionPriority>(PlayerTrackConfig.Node, nameof(PlayerTrackConfig.Priority));
        return new M3SettingsPage("playertrack", "PlayerTrack", FontAwesomeIcon.AddressBook, "Resolve hidden names from PlayerTrack",
            new M3SettingsGroup("resolution", "Name resolution", FontAwesomeIcon.UserCheck, null,
                Nested(Toggle(ConfigSchema.Get<bool>(PlayerTrackConfig.Node, nameof(PlayerTrackConfig.Enabled))),
                    Entry(priority, () => DrawPlayerTrackPriority(priority))),
                new M3SettingsEntry("PT tag", DrawPlayerTrackNote)));
    }

    private void DrawPlayerTrackPage()
    {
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

        using (M3Card.Begin("playertrack_status", "Status", FontAwesomeIcon.Stethoscope,
                   subtitle:
                       "When enabled, party members whose name can't be read from Party Finder packets or the " +
                       "adventure plate are looked up in the PlayerTrack plugin's local database (read-only). " +
                       "This can recover names of players who hide their adventure plate, as long as you have " +
                       "encountered them before."))
        {
            StatusRow(installed ? "PlayerTrack plugin installed" : "PlayerTrack plugin not found",
                null, installed ? M3Severity.Success : M3Severity.Error);
            StatusRow(loaded ? "PlayerTrack is loaded" : "PlayerTrack not currently loaded",
                null, loaded ? M3Severity.Success : M3Severity.Neutral);
            StatusRow(dbExists ? "Database found" : "Database not found",
                dbExists ? svc.DatabasePath : null, dbExists ? M3Severity.Success : M3Severity.Error);
        }

        playerTrackPage.Draw();
    }

    private void DrawPlayerTrackPriority(ConfigSetting<PlayerTrackResolutionPriority> priority)
    {
        SettingRows.Segmented(priority, PrioritySegments, Loc.T(Configuration.PlayerTrack.Priority == PlayerTrackResolutionPriority.CharaCardFirst
            ? "Tries the live adventure plate first (most up-to-date name). " +
              "If the plate is hidden or the lookup fails, falls back to PlayerTrack."
            : "Uses PlayerTrack's stored name first (instant, no network request, works for hidden plates). " +
              "Only queries the adventure plate when PlayerTrack has no record. " +
              "Note: PlayerTrack data can be stale if the player has since renamed or transferred worlds."));
    }

    private static void DrawPlayerTrackNote()
    {
        StatusLine(FontAwesomeIcon.InfoCircle,
            "Names resolved via PlayerTrack are marked with a PT tag in the overlay. Hover a member's " +
            "name (or the tag) to see the name's source, how old the cached data is, and any previous names.", M3.Scheme.OnSurfaceVariant);
    }
}
