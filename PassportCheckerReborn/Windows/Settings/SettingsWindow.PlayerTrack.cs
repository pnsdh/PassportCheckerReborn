using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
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

        using (M3Card.Begin("playertrack_resolution", "Name resolution", FontAwesomeIcon.UserCheck))
        {
            var enabled = cfg.EnablePlayerTrackIntegration;
            if (M3Widgets.RowSwitch("Enable PlayerTrack name resolution", ref enabled,
                    "Reads PlayerTrack's database (read-only) to resolve otherwise-unknown party member names."))
            {
                cfg.EnablePlayerTrackIntegration = enabled;
                cfg.Save();
            }

            if (cfg.EnablePlayerTrackIntegration)
            {
                using var group = M3SubGroup.Begin();

                // Segment labels aren't translated by the library, so they're built per frame in the UI language.
                M3Segment[] priorities =
                [
                    new(Loc.T("Adventure Plate first (freshest)"), FontAwesomeIcon.IdCard),
                    new(Loc.T("PlayerTrack first (fastest)"), FontAwesomeIcon.Bolt),
                ];
                var supporting = cfg.PlayerTrackPriority == PlayerTrackResolutionPriority.CharaCardFirst
                    ? "Tries the live adventure plate first (most up-to-date name). " +
                      "If the plate is hidden or the lookup fails, falls back to PlayerTrack."
                    : "Uses PlayerTrack's stored name first (instant, no network request, works for hidden plates). " +
                      "Only queries the adventure plate when PlayerTrack has no record. " +
                      "Note: PlayerTrack data can be stale if the player has since renamed or transferred worlds.";
                var picked = (int)cfg.PlayerTrackPriority;
                if (M3Widgets.RowSegmented("Resolution priority###pt_priority", ref picked, priorities, supporting))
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
}
