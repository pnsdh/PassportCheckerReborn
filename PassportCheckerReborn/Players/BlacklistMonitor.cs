using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace PassportCheckerReborn.Players;

public sealed class BlacklistMonitor : IDisposable
{
    private readonly Plugin plugin;

    /// <summary>
    /// Set of "Name@World" strings read from the game's BlackList addon (node #9).
    /// Refreshed whenever the BlackList addon is opened/refreshed, and also when
    /// a PF detail pane is opened.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> blacklistedPlayers = new(StringComparer.OrdinalIgnoreCase);

    public BlacklistMonitor(Plugin plugin)
    {
        this.plugin = plugin;

        // ── BlackList addon ──────────────────────────────────────────────────
        Plugin.AddonLifecycle.RegisterListener(
            AddonEvent.PostSetup, "BlackList", OnBlacklistAddonUpdated);
        Plugin.AddonLifecycle.RegisterListener(
            AddonEvent.PostRefresh, "BlackList", OnBlacklistAddonUpdated);

        // Seed the in-memory dict from the persisted JSON cache so the blacklist
        // is ready immediately, before the BlackList addon has been opened.
        SeedBlacklistFromCache();

        // Eagerly read the live string array – it's always in memory even without
        // the BlackList addon being open, so this should succeed straight away and
        // will overwrite the cache seed with the current game state.
        Refresh();
    }

    public void Dispose()
    {
        Plugin.AddonLifecycle.UnregisterListener(OnBlacklistAddonUpdated);
    }

    /// <summary>
    /// Checks if a player is on the local user's blacklist.
    /// </summary>
    public bool IsBlacklisted(string name, string world)
    {
        if (!Plugin.Configuration.EnableBlacklistFeature)
        {
            return false;
        }

        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var result = (!string.IsNullOrEmpty(world) && blacklistedPlayers.ContainsKey($"{name}@{world}"))
                     || blacklistedPlayers.ContainsKey(name);
        //Plugin.Log.Debug($"[PartyFinderManager] IsBlacklisted(\"{name}\"@\"{world}\") = {result}  (cache size={blacklistedPlayers.Count})");
        return result;
    }

    /// <summary>
    /// Seeds <see cref="blacklistedPlayers"/> from the persisted <see cref="BlacklistCache"/>
    /// so the blacklist is available immediately on plugin load, before the first live
    /// read from <c>BlackListStringArray</c>.
    /// </summary>
    private void SeedBlacklistFromCache()
    {
        foreach (var key in plugin.BlacklistCache.GetAllKeys())
        {
            blacklistedPlayers[key] = true;
        }

        //Plugin.Log.Debug($"[PartyFinderManager] Seeded {blacklistedPlayers.Count} entries from BlacklistCache.");
    }

    /// <summary>
    /// Reads all blacklisted player entries from <see cref="BlackListStringArray"/> and
    /// caches them as "Name@World" keys for fast per-frame lookup.
    /// The string array is always present in memory; the BlackList addon does not need
    /// to be open. Also the manual live re-read of the blacklist string array, which saves the result.
    /// </summary>
    public unsafe void Refresh()
    {
        // Logged out (e.g. the plugin loading at the title screen), the game's list is empty, and reading it
        // would wipe the blacklist seeded from disk.
        if (!Plugin.ClientState.IsLoggedIn)
        {
            return;
        }

        var newEntries = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var array = BlackListStringArray.Instance();
            if (array == null)
            {
                return;
            }

            var names = array->PlayerNames;
            var worlds = array->Homeworlds;

            for (var i = 0; i < names.Length; i++)
            {
                var name = names[i].ToString();
                if (string.IsNullOrEmpty(name))
                {
                    break;
                }

                var world = worlds[i].ToString() ?? string.Empty;
                var key = string.IsNullOrEmpty(world) ? name : $"{name}@{world}";
                //Plugin.Log.Debug($"[PartyFinderManager] Blacklist entry [{i}]: \"{key}\"");
                newEntries[key] = true;
            }
        }
        catch (Exception ex)
        {
            // Keep the last good list rather than replacing it with a partial or empty read.
            Plugin.Log.Warning(ex, "[PartyFinderManager] Failed to read BlackList string array.");
            return;
        }

        blacklistedPlayers.Clear();
        foreach (var (k, v) in newEntries)
        {
            blacklistedPlayers[k] = v;
        }

        Plugin.Log.Debug($"[PartyFinderManager] Blacklist cache updated: {blacklistedPlayers.Count} entr{(blacklistedPlayers.Count == 1 ? "y" : "ies")}.");

        // Persist the live snapshot to disk so it survives plugin reloads.
        plugin.BlacklistCache.ReplaceAll(newEntries.Keys);
    }

    private void OnBlacklistAddonUpdated(AddonEvent type, AddonArgs args)
    {
        //Plugin.Log.Debug($"[PartyFinderManager] OnBlacklistAddonUpdated fired (event={type}).");
        Refresh();
    }
}
