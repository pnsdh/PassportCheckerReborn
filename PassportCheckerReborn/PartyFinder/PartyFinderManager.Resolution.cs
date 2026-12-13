using PassportCheckerReborn.Players;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PassportCheckerReborn.PartyFinder;

// Ours, not upstream's: PlayerTrack name resolution, re-checking stale cached names, and a cooldown for players
// whose adventure plate is hidden.
public sealed partial class PartyFinderManager
{
    /// <summary>How old a cached name must be, and how long since it was last re-checked, before a "character
    /// not found" from FFLogs or Tomestone asks the adventure plate again (as upstream).</summary>
    private static readonly TimeSpan NotFoundRefreshInterval = TimeSpan.FromDays(1);

    /// <summary>
    /// ContentId → last time the adventure plate was found hidden. Session-scoped, so a restart re-checks once;
    /// the cooldown length is <see cref="Configuration.PrivatePlayerReverifyCooldownHours"/>.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, DateTime> lastHiddenPlateAttempt = new();

    /// <summary>A cached name older than this is re-checked against the adventure plate (configurable).</summary>
    private static TimeSpan StaleNameThreshold => TimeSpan.FromDays(Math.Max(1, Plugin.Configuration.StaleNameThresholdDays));

    /// <summary>Minimum time between re-checks of the same stale name, success or failure (configurable).</summary>
    private static TimeSpan ReverifyCooldown => TimeSpan.FromHours(Math.Max(1, Plugin.Configuration.ReverifyCooldownHours));

    private bool PlayerTrackUsable => Plugin.Configuration.EnablePlayerTrackIntegration && plugin.PlayerTrackService?.IsUsable == true;

    private bool CanResolveNames()
    {
        return plugin.CharaCards.IsAvailable || PlayerTrackUsable;
    }

    private bool IsRecentlyHiddenPlate(ulong contentId)
    {
        var cooldown = TimeSpan.FromHours(Math.Max(1, Plugin.Configuration.PrivatePlayerReverifyCooldownHours));
        return lastHiddenPlateAttempt.TryGetValue(contentId, out var last) && DateTime.UtcNow - last < cooldown;
    }

    private bool AnyMemberNeedsReverify(List<PartyMemberInfo> members)
    {
        foreach (var member in members)
        {
            if (member.IsResolved && member.ContentId != 0
                && plugin.CidCache.ShouldReverify(member.ContentId, StaleNameThreshold, ReverifyCooldown))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// With PlayerTrack set to go first, or when the adventure plate cannot be asked, tries PlayerTrack for every
    /// pending member. Runs off the framework thread, as it reads PlayerTrack's database.
    /// </summary>
    private async Task ResolveFromPlayerTrackFirstAsync(CancellationToken ct)
    {
        var playerTrackFirst = Plugin.Configuration.PlayerTrackPriority == PlayerTrackResolutionPriority.PlayerTrackFirst;
        if (!PlayerTrackUsable || (!playerTrackFirst && plugin.CharaCards.IsAvailable))
        {
            return;
        }

        await Task.Run(() =>
        {
            foreach (var contentId in MemberIdsIn(MemberNameState.Pending))
            {
                ct.ThrowIfCancellationRequested();
                if (TryGetMember(contentId, out var member))
                {
                    TryApplyPlayerTrack(member);
                }
            }
        }, ct);
    }

    /// <summary>With the adventure plate set to go first, PlayerTrack is the fallback when it gives no name.</summary>
    private bool TryApplyPlayerTrackFallback(PartyMemberInfo member)
    {
        return PlayerTrackUsable
            && Plugin.Configuration.PlayerTrackPriority == PlayerTrackResolutionPriority.CharaCardFirst
            && TryApplyPlayerTrack(member);
    }

    /// <summary>
    /// Looks the member up in PlayerTrack's database and, when found, shows that name and caches it (marked as
    /// PlayerTrack-sourced, so live data replaces it). Never throws.
    /// </summary>
    private bool TryApplyPlayerTrack(PartyMemberInfo member)
    {
        try
        {
            var record = plugin.PlayerTrackService.Resolve(member.ContentId);
            if (record is null || string.IsNullOrEmpty(record.Name))
            {
                return false;
            }

            // PlayerTrack's own name history seeds the entry's previous names.
            var seedHistory = new List<PreviousName>(record.PreviousNames.Count);
            foreach (var previous in record.PreviousNames)
            {
                seedHistory.Add(new PreviousName(previous.Name, previous.WorldId, previous.WorldName, previous.Changed));
            }

            plugin.CidCache.SetFromPlayerTrack(
                member.ContentId, record.Name, record.WorldId, record.WorldName, record.LastSeen, seedHistory);

            return UpdateMember(member.ContentId, current => current with
            {
                Name = record.Name,
                World = record.WorldName,
                WorldId = record.WorldId,
                NameState = MemberNameState.Resolved,
                FromPlayerTrack = true,
            });
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyFinderManager] PlayerTrack lookup failed.");
            return false;
        }
    }

    /// <summary>
    /// Asks the adventure plate again for a member whose cached name is old, in case they renamed or moved world.
    /// The attempt is recorded first, so a hidden plate or a timeout still backs off.
    /// </summary>
    private async Task<bool> ReverifyStaleNameAsync(ulong contentId, CancellationToken ct)
    {
        if (!TryGetMember(contentId, out var member) || !member.IsResolved
            || !plugin.CidCache.ShouldReverify(contentId, StaleNameThreshold, ReverifyCooldown))
        {
            return false;
        }

        plugin.CidCache.MarkVerifyAttempt(contentId);

        var result = await plugin.CharaCards.RequestAsync(contentId, ct);
        ct.ThrowIfCancellationRequested();
        if (result is not { Name.Length: > 0 } resolved)
        {
            return false;
        }

        // Set() also clears the staleness and records a rename in the name history.
        var world = GetWorldName(resolved.WorldId);
        plugin.CidCache.Set(contentId, resolved.Name, resolved.WorldId, world);

        // A world transfer under the same name counts too: lookups must go to the new world.
        var changed = resolved.Name != member.Name || resolved.WorldId != member.WorldId || world != member.World;
        if (changed || member.FromPlayerTrack)
        {
            UpdateMember(contentId, current => current with
            {
                Name = resolved.Name,
                World = world,
                WorldId = resolved.WorldId,
                FromPlayerTrack = false,
            });
        }

        return true;
    }
}
