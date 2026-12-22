using PassportCheckerReborn.Config;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PassportCheckerReborn.Players;

public sealed class CidCache : IDisposable
{
    private readonly ConfigSiblingFile file;

    // ConcurrentDictionary: read on the framework/UI thread and written from the background name-resolution
    // task; Serialize() also enumerates it. Read-modify-writes (Set/MarkVerifyAttempt) aren't atomic across the
    // TryGetValue+assign pair, but a raced merge just loses a history entry — it can never corrupt the map.
    private readonly ConcurrentDictionary<ulong, CidCacheEntry> entries = new();
    private volatile bool dirty;
    private volatile bool saveRequested;

    /// <summary>Maximum number of previous names retained per entry.</summary>
    private const int MaxPreviousNames = 10;

    public CidCache()
    {
        file = new ConfigSiblingFile(Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "cid_cache.json"), 1, "saved player names", Serialize,
            serializeInBackground: true);
        Load();
    }

    public int Count => entries.Count;

    public bool TryGet(ulong contentId, out CidCacheEntry? entry)
        => entries.TryGetValue(contentId, out entry);

    /// <summary>
    /// Writes (or overwrites) the cached entry for the given Content ID with freshly-obtained live
    /// data (PF packet / adventure plate). Always overwrites — live data is the freshest source.
    /// If the name changed, the old name is folded into the entry's <see cref="CidCacheEntry.PreviousNames"/>,
    /// and the stale re-verification back-off is reset.
    /// </summary>
    public void Set(ulong contentId, string name, ushort worldId, string worldName)
    {
        if (contentId == 0 || string.IsNullOrEmpty(name))
        {
            return;
        }

        entries.TryGetValue(contentId, out var existing);
        entries[contentId] = new CidCacheEntry(name, worldId, worldName, DateTime.UtcNow)
        {
            Source = NameSource.Live,
            PreviousNames = MergeHistory(existing, name, null),
            LastVerifyAttempt = null,
        };
        dirty = true;
    }

    /// <summary>
    /// Writes a PlayerTrack-sourced entry (name/world) using PlayerTrack's own last-seen time as the
    /// entry's data age, seeding the name history from PlayerTrack's recorded previous names. Does NOT
    /// overwrite an existing live entry — live data is always preferred over PlayerTrack.
    /// </summary>
    public void SetFromPlayerTrack(
        ulong contentId, string name, ushort worldId, string worldName,
        DateTime playerTrackLastSeen, IReadOnlyList<PreviousName>? seedHistory)
    {
        if (contentId == 0 || string.IsNullOrEmpty(name))
        {
            return;
        }

        entries.TryGetValue(contentId, out var existing);

        // Never downgrade a live entry to PlayerTrack data.
        if (existing is { Source: NameSource.Live })
        {
            return;
        }

        entries[contentId] = new CidCacheEntry(name, worldId, worldName, playerTrackLastSeen)
        {
            Source = NameSource.PlayerTrack,
            PreviousNames = MergeHistory(existing, name, seedHistory),
            LastVerifyAttempt = existing?.LastVerifyAttempt,
        };
        dirty = true;
    }

    /// <summary>
    /// Returns <c>true</c> if the entry for <paramref name="contentId"/> is older than
    /// <paramref name="staleAfter"/> and hasn't had a re-verification attempt within
    /// <paramref name="retryCooldown"/> (so callers don't re-check the same stale name every time).
    /// </summary>
    public bool ShouldReverify(ulong contentId, TimeSpan staleAfter, TimeSpan retryCooldown)
    {
        if (!entries.TryGetValue(contentId, out var e))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        if (now - e.LastSeen < staleAfter)
        {
            return false;
        }

        return e.LastVerifyAttempt is not { } last || now - last >= retryCooldown;
    }

    /// <summary>Records that a stale re-verification was just attempted for the given Content ID
    /// (whether it succeeded or not), so the retry cooldown starts.</summary>
    public void MarkVerifyAttempt(ulong contentId)
    {
        if (entries.TryGetValue(contentId, out var e))
        {
            entries[contentId] = e with { LastVerifyAttempt = DateTime.UtcNow };
            dirty = true;
        }
    }

    /// <summary>
    /// Builds the previous-name list for a new write: the displaced current name (if changed) plus any
    /// seed history and the existing history, de-duplicated by name (keeping the most recent), newest
    /// first, capped. Returns <c>null</c> when empty.
    /// </summary>
    private static IReadOnlyList<PreviousName>? MergeHistory(
        CidCacheEntry? existing, string newName, IReadOnlyList<PreviousName>? seedHistory)
    {
        var candidates = new List<PreviousName>();

        if (existing != null && !string.IsNullOrEmpty(existing.Name)
            && !string.Equals(existing.Name, newName, StringComparison.Ordinal))
        {
            candidates.Add(new PreviousName(existing.Name, existing.WorldId, existing.WorldName, existing.LastSeen));
        }

        if (existing?.PreviousNames != null)
        {
            candidates.AddRange(existing.PreviousNames);
        }

        if (seedHistory != null)
        {
            candidates.AddRange(seedHistory);
        }

        // The most recent sighting of each name other than the new one (the first wins a tie).
        var newestByName = new Dictionary<string, PreviousName>(StringComparer.Ordinal);
        foreach (var p in candidates)
        {
            if (string.IsNullOrEmpty(p.Name) || string.Equals(p.Name, newName, StringComparison.Ordinal))
            {
                continue;
            }

            if (!newestByName.TryGetValue(p.Name, out var kept) || p.SeenUntil > kept.SeenUntil)
            {
                newestByName[p.Name] = p;
            }
        }

        // Newest first, capped.
        var merged = new List<PreviousName>(newestByName.Values);
        merged.Sort((a, b) => b.SeenUntil.CompareTo(a.SeenUntil));
        if (merged.Count > MaxPreviousNames)
        {
            merged.RemoveRange(MaxPreviousNames, merged.Count - MaxPreviousNames);
        }

        return merged.Count == 0 ? null : merged;
    }

    /// <summary>
    /// Removes every cached entry and deletes the file with every copy kept of it. Backs the settings "clear cached
    /// names" action so the user can wipe stored name/world/history data on demand (the cache is otherwise
    /// kept indefinitely by design, since a Content ID's last-known name never expires).
    /// </summary>
    public void Clear()
    {
        entries.Clear();
        dirty = false;
        saveRequested = false;
        file.Erase();
        Plugin.Log.Information("[CidCache] Cleared all cached names.");
    }

    /// <summary>
    /// Asks for pending changes to be written; the next <see cref="Update"/> does it. Called from the framework thread
    /// and from the background resolve task, while the file's timer belongs to the framework thread.
    /// </summary>
    public void Save()
    {
        if (dirty)
        {
            dirty = false;
            saveRequested = true;
        }
    }

    public void Update(long now)
    {
        if (saveRequested)
        {
            saveRequested = false;
            file.MarkChanged();
        }

        file.Update(now);
    }

    public void Dispose()
    {
        Save();
        Update(0);
        file.Flush();
    }

    private string Serialize()
    {
        return JsonSerializer.Serialize(entries);
    }

    private void Load()
    {
        if (file.Load<Dictionary<string, CidCacheEntry>>() is not { } saved)
        {
            return;
        }

        foreach (var (key, entry) in saved)
        {
            if (ulong.TryParse(key, out var contentId) && contentId != 0 && !string.IsNullOrEmpty(entry?.Name))
            {
                entries[contentId] = entry;
            }
        }
    }
}
