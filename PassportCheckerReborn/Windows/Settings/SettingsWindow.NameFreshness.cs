using System;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private void DrawNameFreshnessCard()
    {
        var cfg = Configuration;

        // Name freshness — re-verify stale cached names against the adventure plate. Independent of the
        // member overlay (it maintains the shared name cache), so it stays available regardless.
        using (M3Card.Begin("overlays_name_freshness", "Name freshness", FontAwesomeIcon.History,
                   subtitle: "Keeps cached player names up to date."))
        {
            var reverify = cfg.EnableStaleNameReverification;
            if (M3Widgets.RowSwitch("Re-verify stale player names via adventure plate", ref reverify,
                    "When a cached name is older than the threshold below, quietly re-checks it against the player's adventure plate. Throttled by the cooldown so the same stale name isn't re-checked constantly; detected renames are recorded in the name history."))
            {
                cfg.EnableStaleNameReverification = reverify;
                cfg.Save();
            }

            // The units go in the slider's format string, which the library doesn't translate.
            var hours = "%.0f" + Loc.T(" h");
            if (cfg.EnableStaleNameReverification)
            {
                using var group = M3SubGroup.Begin();

                var staleDays = (float)cfg.StaleNameThresholdDays;
                if (M3Widgets.RowDragFloat("Stale after", ref staleDays, 1f, 90f, "%.0f" + Loc.T(" days"), step: 1f))
                {
                    cfg.StaleNameThresholdDays = (int)MathF.Round(staleDays);
                    savePending = true;
                }

                var cooldownHours = (float)cfg.ReverifyCooldownHours;
                if (M3Widgets.RowDragFloat("Retry cooldown", ref cooldownHours, 1f, 168f, hours, step: 1f))
                {
                    cfg.ReverifyCooldownHours = (int)MathF.Round(cooldownHours);
                    savePending = true;
                }
            }

            var privateCooldown = (float)cfg.PrivatePlayerReverifyCooldownHours;
            if (M3Widgets.RowDragFloat("Re-check hidden (Private) players every", ref privateCooldown, 1f, 72f, hours,
                    "How often to re-attempt an adventure-plate lookup for players whose plate is hidden. Higher = fewer wasted requests, but slower to notice if they make their plate public.",
                    step: 1f))
            {
                cfg.PrivatePlayerReverifyCooldownHours = (int)MathF.Round(privateCooldown);
                savePending = true;
            }
        }
    }
}
