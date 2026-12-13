using System;
using System.Collections.Generic;

namespace PassportCheckerReborn.Players;

/// <summary>
/// A single cached entry mapping a Content ID to a player's last-known name and world.
/// </summary>
/// <param name="Name">The player's last-known character name.</param>
/// <param name="WorldId">The player's last-known home-world ID.</param>
/// <param name="WorldName">The player's last-known home-world name (denormalised for display).</param>
/// <param name="LastSeen">UTC timestamp of when the underlying name observation was made
/// (live = when confirmed; PlayerTrack = when PlayerTrack last saw the player). This is the
/// entry's "data age" and drives stale re-verification.</param>
public sealed record CidCacheEntry(
    string Name,
    ushort WorldId,
    string WorldName,
    DateTime LastSeen)
{
    /// <summary>Origin of this name. Defaults to <see cref="NameSource.Live"/>.</summary>
    public NameSource Source { get; init; } = NameSource.Live;

    /// <summary>Names this Content ID was previously seen under (most recent first). <c>null</c> when none.</summary>
    public IReadOnlyList<PreviousName>? PreviousNames { get; init; }

    /// <summary>UTC time a stale re-verification was last attempted (success or failure), used to throttle retries.</summary>
    public DateTime? LastVerifyAttempt { get; init; }
}
