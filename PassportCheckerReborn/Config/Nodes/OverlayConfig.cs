namespace PassportCheckerReborn.Config;

[ConfigNode(Node)]
public sealed class OverlayConfig
{
    public const string Node = "overlays";

    [LegacyKey("ShowMemberInfoOverlay")]
    [Setting("Show member info overlay", "Opens the overlay beside a listing's details.")]
    public bool ShowMemberInfo { get; set; } = true;

    [LegacyKey("OnlyShowOverlayForHighEndDuties")]
    [DependsOn(nameof(ShowMemberInfo))]
    [Setting("High-end duties only", "Hides the overlay for listings that aren't high-end duties.")]
    public bool HighEndOnly { get; set; } = true;

    [LegacyKey("ShowOverlayOnLeftSide")]
    [DependsOn(nameof(ShowMemberInfo))]
    [Setting("Side", "Which side of the listing details the overlay sits on.", Keywords = "left right position")]
    public bool OnLeftSide { get; set; } = true;

    [LegacyKey("ShowResolvedPlayerNames")]
    [DependsOn(nameof(ShowMemberInfo))]
    [Setting("Show resolved player names", "Shows Name@World once a player is resolved, instead of \"Player 1\".")]
    public bool ShowResolvedNames { get; set; }

    // Fork: known players are highlighted by source, see KnownPlayersConfig.

    [LegacyKey("ShowPartyJobIcons")]
    [Setting("Show job icons", "Shows each player's job icon in the member info and party list overlays.")]
    public bool ShowJobIcons { get; set; } = true;

    [LegacyKey("EnableBlacklistFeature")]
    [Setting("Flag blacklisted players", "Marks players on your in-game blacklist with a BL tag in the member info overlay.")]
    public bool FlagBlacklisted { get; set; } = true;
}
