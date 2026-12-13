using System;

namespace PassportCheckerReborn.Players;

/// <summary>
/// A single persisted blacklist entry holding the player's name and world.
/// </summary>
/// <param name="Name">The player's character name.</param>
/// <param name="World">The player's home-world name (empty string if unknown).</param>
/// <param name="LastSeen">UTC timestamp of the most recent time this entry was written.</param>
public sealed record BlacklistCacheEntry(
    string Name,
    string World,
    DateTime LastSeen);
