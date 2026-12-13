using Lumina.Excel.Sheets;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PassportCheckerReborn.PartyFinder;

public sealed partial class PartyFinderManager
{
    private const int MaxListingSlots = 48;

    private readonly List<PartyMemberInfo> currentMembers = [];

    // Read on the framework thread and changed from the background resolve task (PlayerTrack reads run off the
    // framework thread), so every access goes through this lock; none holds it across an await.
    private readonly object membersLock = new();

    private readonly ConcurrentDictionary<ulong, Lazy<Task<CidCacheEntry?>>> refreshes = new();
    private CancellationTokenSource? resolveCts;

    // The resolve task's token, flowing through all of its steps. A listing change cancels it before clearing the
    // list, and member writes check it under the lock, so a step finishing late can't touch the next listing's
    // members (e.g. mark them unresolved).
    private static readonly AsyncLocal<CancellationToken> ResolveToken = new();

    // Cancelled on Dispose, so a name refresh still waiting on a plate request stops instead of writing afterwards.
    private readonly CancellationTokenSource lifetimeCts = new();

    /// <summary>A snapshot of the current members, safe to enumerate while the resolve task changes the list.</summary>
    public IReadOnlyList<PartyMemberInfo> CurrentMembers
    {
        get
        {
            lock (membersLock)
            {
                return currentMembers.ToArray();
            }
        }
    }

    public bool HasPendingMembers
    {
        get
        {
            lock (membersLock)
            {
                return currentMembers.Exists(static member => member.NameState == MemberNameState.Pending);
            }
        }
    }

    public async Task<PartyMemberInfo?> RefreshMemberAsync(PartyMemberInfo member)
    {
        if (member.ContentId == 0)
        {
            return null;
        }

        // Lazy, so two callers at once share one plate request instead of each starting one.
        var refresh = refreshes.GetOrAdd(member.ContentId,
            contentId => new Lazy<Task<CidCacheEntry?>>(() => Task.Run(() => RefreshEntryAsync(contentId))));
        CidCacheEntry? entry;
        try
        {
            entry = await refresh.Value;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            refreshes.TryRemove(KeyValuePair.Create(member.ContentId, refresh));
        }

        if (entry == null || (entry.Name == member.Name && entry.WorldId == member.WorldId))
        {
            return null;
        }

        var renamed = member with
        {
            Name = entry.Name,
            World = entry.WorldName,
            WorldId = entry.WorldId,
            FromPlayerTrack = entry.Source == NameSource.PlayerTrack,
        };

        // Shown under the new name too, so the result looked up for it lines up with the row.
        UpdateMember(member.ContentId, current => current.IsResolved
            ? current with { Name = renamed.Name, World = renamed.World, WorldId = renamed.WorldId, FromPlayerTrack = renamed.FromPlayerTrack }
            : current);
        return renamed;
    }

    private void RefreshMembers()
    {
        CancelNameResolution();
        ClearMembers();

        if (currentDetailedPost is not { LeaderContentId: not 0 } post)
        {
            return;
        }

        try
        {
            var classJobSheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
            var canResolve = CanResolveNames();
            var leaderJob = "???";
            var members = new List<PartyMemberInfo>();

            var slots = post.TotalSlots is > 0 and <= MaxListingSlots ? (int)post.TotalSlots : MaxListingSlots;
            for (var i = 0; i < slots; i++)
            {
                var contentId = post.MemberContentIds[i];
                if (contentId == 0)
                {
                    continue;
                }

                var job = classJobSheet.GetRowOrDefault(post.Jobs[i])?.Abbreviation.ToString() ?? "???";
                if (contentId == post.LeaderContentId)
                {
                    leaderJob = job;
                }
                else
                {
                    members.Add(CreateMember(contentId, job, canResolve));
                }
            }

            var leaderName = post.LeaderString;
            if (string.IsNullOrEmpty(leaderName))
            {
                members.Insert(0, CreateMember(post.LeaderContentId, leaderJob, canResolve));
            }
            else
            {
                var leaderWorld = GetWorldName(post.HomeWorld);
                plugin.CidCache.Set(post.LeaderContentId, leaderName, post.HomeWorld, leaderWorld);
                members.Insert(0, new PartyMemberInfo(leaderName, leaderWorld, leaderJob, post.LeaderContentId, post.HomeWorld));
            }

            var hasPending = false;
            foreach (var member in members)
            {
                hasPending |= member.NameState == MemberNameState.Pending;
            }

            lock (membersLock)
            {
                currentMembers.AddRange(members);
            }

            var reverify = plugin.CharaCards.IsAvailable && Plugin.Configuration.EnableStaleNameReverification
                && AnyMemberNeedsReverify(members);
            if (hasPending || reverify)
            {
                resolveCts = new CancellationTokenSource();
                _ = ResolvePendingMembersAsync(resolveCts.Token);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyFinderManager] Failed to read member data.");
        }
    }

    private PartyMemberInfo CreateMember(ulong contentId, string job, bool canResolve)
    {
        if (plugin.CidCache.TryGet(contentId, out var known) && known != null && !string.IsNullOrEmpty(known.Name))
        {
            return new PartyMemberInfo(known.Name, known.WorldName, job, contentId, known.WorldId)
            {
                FromPlayerTrack = known.Source == NameSource.PlayerTrack,
            };
        }

        var state = canResolve ? MemberNameState.Pending : MemberNameState.Unresolved;
        return new PartyMemberInfo(string.Empty, string.Empty, job, contentId, NameState: state);
    }

    private void CancelNameResolution()
    {
        resolveCts?.Cancel();
        resolveCts?.Dispose();
        resolveCts = null;
    }

    /// <summary>
    /// Resolves the pending members through PlayerTrack and the adventure plate, in the order the settings ask
    /// for, then re-checks stale cached names.
    /// </summary>
    private async Task ResolvePendingMembersAsync(CancellationToken ct)
    {
        ResolveToken.Value = ct;
        try
        {
            await ResolveFromPlayerTrackFirstAsync(ct);

            var resolvedAny = false;
            if (plugin.CharaCards.IsAvailable)
            {
                foreach (var contentId in MemberIdsIn(MemberNameState.Pending))
                {
                    resolvedAny |= await TryResolveAsync(ResolveFromCharaCardAsync, contentId, ct);
                }

                if (Plugin.Configuration.EnableStaleNameReverification)
                {
                    foreach (var contentId in MemberIdsIn(MemberNameState.Resolved))
                    {
                        resolvedAny |= await TryResolveAsync(ReverifyStaleNameAsync, contentId, ct);
                    }
                }
            }
            else
            {
                ct.ThrowIfCancellationRequested();

                // Nothing is left to try, and a member left pending keeps the lookup buttons disabled.
                foreach (var contentId in MemberIdsIn(MemberNameState.Pending))
                {
                    UpdateMember(contentId, member => member with { NameState = MemberNameState.Unresolved });
                }
            }

            if (resolvedAny)
            {
                plugin.CidCache.Save();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyFinderManager] Failed to resolve member names.");
        }
    }

    /// <summary>Runs one member's step; a failure other than cancellation only skips that member.</summary>
    private static async Task<bool> TryResolveAsync(
        Func<ulong, CancellationToken, Task<bool>> step, ulong contentId, CancellationToken ct)
    {
        try
        {
            return await step(contentId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Plugin.Log.Warning(ex, "[PartyFinderManager] Failed to resolve a member name.");
            return false;
        }
    }

    private async Task<bool> ResolveFromCharaCardAsync(ulong contentId, CancellationToken ct)
    {
        if (!TryGetMember(contentId, out var member) || member.NameState != MemberNameState.Pending)
        {
            return false;
        }

        // A plate recently found hidden is not asked for again until the cooldown ends.
        var recentlyHidden = IsRecentlyHiddenPlate(contentId);
        var result = recentlyHidden ? null : await plugin.CharaCards.RequestAsync(contentId, ct);
        ct.ThrowIfCancellationRequested();

        if (result is { Name.Length: > 0 } resolved)
        {
            lastHiddenPlateAttempt.TryRemove(contentId, out _);
            StoreResolvedName(contentId, resolved);
            return true;
        }

        if (TryApplyPlayerTrackFallback(member))
        {
            return false;
        }

        if (recentlyHidden || result is { IsHidden: true })
        {
            // Only a fresh answer restarts the cooldown, so that it can run out.
            if (!recentlyHidden)
            {
                lastHiddenPlateAttempt[contentId] = DateTime.UtcNow;
            }

            UpdateMember(contentId, current => current with { NameState = MemberNameState.Private });
        }
        else if (result != null)
        {
            // The plate came back without a name (seen for some cross-data-center players); the member stays.
            UpdateMember(contentId, current => current with { NameState = MemberNameState.Unresolved });
        }
        else
        {
            // Timed out: the slot cannot be resolved, so it is dropped.
            RemoveMember(contentId);
        }

        return false;
    }

    private void StoreResolvedName(ulong contentId, CharaCardResult resolved)
    {
        var world = GetWorldName(resolved.WorldId);
        plugin.CidCache.Set(contentId, resolved.Name, resolved.WorldId, world);

        UpdateMember(contentId, member => member with
        {
            Name = resolved.Name,
            World = world,
            WorldId = resolved.WorldId,
            NameState = MemberNameState.Resolved,
            FromPlayerTrack = false,
        });
    }

    private async Task<CidCacheEntry?> RefreshEntryAsync(ulong contentId)
    {
        var cache = plugin.CidCache;
        var due = await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (!plugin.CharaCards.IsAvailable || IsRecentlyHiddenPlate(contentId)
                || !cache.ShouldReverify(contentId, NotFoundRefreshInterval, NotFoundRefreshInterval))
            {
                return false;
            }

            cache.MarkVerifyAttempt(contentId);
            return true;
        });

        if (due)
        {
            switch (await plugin.CharaCards.RequestAsync(contentId, lifetimeCts.Token))
            {
                case { Name.Length: > 0 } resolved:
                    lastHiddenPlateAttempt.TryRemove(contentId, out _);
                    StoreResolvedName(contentId, resolved);
                    break;

                case { IsHidden: true }:
                    lastHiddenPlateAttempt[contentId] = DateTime.UtcNow;
                    break;
            }
        }

        return cache.TryGet(contentId, out var entry) ? entry : null;
    }

    private List<ulong> MemberIdsIn(MemberNameState state)
    {
        var ids = new List<ulong>();
        lock (membersLock)
        {
            foreach (var member in currentMembers)
            {
                if (member.ContentId != 0 && member.NameState == state)
                {
                    ids.Add(member.ContentId);
                }
            }
        }

        return ids;
    }

    private bool TryGetMember(ulong contentId, out PartyMemberInfo member)
    {
        lock (membersLock)
        {
            var index = currentMembers.FindIndex(m => m.ContentId == contentId);
            member = index >= 0 ? currentMembers[index] : null!;
            return index >= 0;
        }
    }

    private bool UpdateMember(ulong contentId, Func<PartyMemberInfo, PartyMemberInfo> update)
    {
        lock (membersLock)
        {
            if (ResolveToken.Value.IsCancellationRequested)
            {
                return false;
            }

            var index = currentMembers.FindIndex(m => m.ContentId == contentId);
            if (index < 0)
            {
                return false;
            }

            currentMembers[index] = update(currentMembers[index]);
            return true;
        }
    }

    private void RemoveMember(ulong contentId)
    {
        lock (membersLock)
        {
            if (ResolveToken.Value.IsCancellationRequested)
            {
                return;
            }

            currentMembers.RemoveAll(m => m.ContentId == contentId);
        }
    }

    private void ClearMembers()
    {
        lock (membersLock)
        {
            currentMembers.Clear();
        }
    }
}
