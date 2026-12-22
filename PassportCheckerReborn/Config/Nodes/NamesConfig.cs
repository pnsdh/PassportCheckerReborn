namespace PassportCheckerReborn.Config;

// Fork: how cached player names are kept fresh.
[ConfigNode(Node)]
public sealed class NamesConfig
{
    public const string Node = "names";

    [LegacyKey("EnableStaleNameReverification")]
    [Setting("Re-verify stale player names via adventure plate", "When a cached name is older than the threshold below, quietly re-checks it against the player's adventure plate. Throttled by the cooldown so the same stale name isn't re-checked constantly; detected renames are recorded in the name history.")]
    public bool Reverify { get; set; } = true;

    [LegacyKey("StaleNameThresholdDays")]
    [DependsOn(nameof(Reverify))]
    [SettingRange(1, 90, 1, Format = "%.0f days")]
    [Setting("Stale after", "")]
    public int StaleDays { get; set; } = 14;

    [LegacyKey("ReverifyCooldownHours")]
    [DependsOn(nameof(Reverify))]
    [SettingRange(1, 168, 1, Format = "%.0f h")]
    [Setting("Retry cooldown", "")]
    public int RetryHours { get; set; } = 24;

    [LegacyKey("PrivatePlayerReverifyCooldownHours")]
    [SettingRange(1, 72, 1, Format = "%.0f h")]
    [Setting("Re-check hidden (Private) players every", "How often to re-attempt an adventure-plate lookup for players whose plate is hidden. Higher = fewer wasted requests, but slower to notice if they make their plate public.")]
    public int PrivateRetryHours { get; set; } = 6;
}
