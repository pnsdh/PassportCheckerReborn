namespace PassportCheckerReborn.Players;

/// <summary>Where a cached name originally came from.</summary>
public enum NameSource
{
    /// <summary>Live game data — PF listing packet or adventure plate (CharaCard).</summary>
    Live,

    /// <summary>Read from the PlayerTrack plugin's database.</summary>
    PlayerTrack,
}
