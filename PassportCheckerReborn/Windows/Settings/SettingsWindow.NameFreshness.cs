using PassportCheckerReborn.Config;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    /// <summary>
    /// Re-checking stale cached names against the adventure plate. Independent of the member overlay (it maintains
    /// the shared name cache), so it stays available when the overlay is off.
    /// </summary>
    private static M3SettingsGroup BuildNameFreshnessGroup()
    {
        return new M3SettingsGroup("name_freshness", "Name freshness", FontAwesomeIcon.History, "Keeps cached player names up to date.",
            Nested(Toggle(ConfigSchema.Get<bool>(NamesConfig.Node, nameof(NamesConfig.Reverify))),
                Interval(nameof(NamesConfig.StaleDays)),
                Interval(nameof(NamesConfig.RetryHours))),
            Interval(nameof(NamesConfig.PrivateRetryHours)));
    }

    private static M3SettingsEntry Interval(string key)
    {
        var setting = ConfigSchema.Get<int>(NamesConfig.Node, key);
        return Entry(setting, () => SettingRows.Slider(setting));
    }
}
