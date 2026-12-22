namespace PassportCheckerReborn.Config;

// Fork: names from the PlayerTrack plugin's local database.
[ConfigNode(Node)]
public sealed class PlayerTrackConfig
{
    public const string Node = "playertrack";

    [LegacyKey("EnablePlayerTrackIntegration")]
    [Setting("Enable PlayerTrack name resolution", "Reads PlayerTrack's database (read-only) to resolve otherwise-unknown party member names.")]
    public bool Enabled { get; set; } = true;

    [LegacyKey("PlayerTrackPriority")]
    [DependsOn(nameof(Enabled))]
    [Setting("Resolution priority", "")]
    public PlayerTrackResolutionPriority Priority { get; set; } = PlayerTrackResolutionPriority.CharaCardFirst;
}
