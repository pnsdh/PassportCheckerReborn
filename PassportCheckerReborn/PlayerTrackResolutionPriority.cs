namespace PassportCheckerReborn;

/// <summary>
/// Determines which source is consulted first when resolving a party member's
/// name that is not already in the in-memory/persistent PF caches.
/// </summary>
public enum PlayerTrackResolutionPriority
{
    /// <summary>Query the game's adventure plate (CharaCard) first — freshest data,
    /// but fails when the plate is hidden. Falls back to PlayerTrack on failure.</summary>
    CharaCardFirst,

    /// <summary>Use PlayerTrack's stored data first — instant and works for hidden
    /// plates, but may be stale (the player could have renamed/transferred).
    /// Falls back to CharaCard only when PlayerTrack has no record.</summary>
    PlayerTrackFirst,
}
