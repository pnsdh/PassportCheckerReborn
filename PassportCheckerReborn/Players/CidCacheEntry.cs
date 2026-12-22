using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PassportCheckerReborn.Players;

public sealed record CidCacheEntry(
    string Name,
    ushort WorldId,
    string WorldName,
    DateTime LastSeen)
{
    /// <summary>Origin of this name. Defaults to <see cref="NameSource.Live"/>.</summary>
    public NameSource Source { get; init; } = NameSource.Live;

    /// <summary>Names this Content ID was previously seen under (most recent first). <c>null</c> when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PreviousName>? PreviousNames { get; init; }

    /// <summary>UTC time a stale re-verification was last attempted (success or failure), used to throttle retries.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastVerifyAttempt { get; init; }
}
