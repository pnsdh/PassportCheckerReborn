using System.Numerics;

namespace PassportCheckerReborn.Config;

// Fork: known players by source (friends, free company, linkshells), in place of upstream's single
// HighlightKnownPlayers / KnownPlayerColor in OverlayConfig.
[ConfigNode(Node)]
public sealed class KnownPlayersConfig
{
    public const string Node = "knownplayers";

    [LegacyKey("HighlightFriends")]
    [Setting("Friends", "")]
    public bool Friends { get; set; } = true;

    [LegacyKey("HighlightFreeCompanyMembers")]
    [Setting("Free company members", "")]
    public bool FreeCompany { get; set; } = true;

    [LegacyKey("HighlightLinkshellMembers")]
    [Setting("Linkshell members", "")]
    public bool Linkshell { get; set; } = true;

    [LegacyKey("HighlightCrossWorldLinkshellMembers")]
    [Setting("Cross-world linkshell members", "")]
    public bool CrossWorldLinkshell { get; set; } = true;

    [LegacyKey("KnownPlayerHighlightColor")]
    [Setting("Highlight color", "The tint used for known players' rows.")]
    public Vector4 HighlightColor { get; set; } = new(0.35f, 0.78f, 0.55f, 1f);
}
