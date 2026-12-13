using System;

namespace PassportCheckerReborn.Players;

/// <summary>A name a Content ID was previously seen under, before the current one.</summary>
/// <param name="Name">The previous character name.</param>
/// <param name="WorldId">The home-world ID at that time.</param>
/// <param name="WorldName">The home-world name at that time (denormalised for display).</param>
/// <param name="SeenUntil">UTC timestamp of roughly when this name was last valid / replaced.</param>
public sealed record PreviousName(
    string Name,
    ushort WorldId,
    string WorldName,
    DateTime SeenUntil);
