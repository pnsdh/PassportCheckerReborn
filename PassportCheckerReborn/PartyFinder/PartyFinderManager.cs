using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;

namespace PassportCheckerReborn.PartyFinder;

public sealed partial class PartyFinderManager : IDisposable
{
    private readonly Plugin plugin;

    private Hook<AgentLookingForGroup.Delegates.PopulateListingData>? populateListingHook;

    private AgentLookingForGroup.Detailed? currentDetailedPost;

    public PartyFinderManager(Plugin plugin)
    {
        this.plugin = plugin;

        var lifecycle = Plugin.AddonLifecycle;
        lifecycle.RegisterListener(AddonEvent.PostSetup, "LookingForGroupDetail", OnPFDetailSetup);
        lifecycle.RegisterListener(AddonEvent.PostRefresh, "LookingForGroupDetail", OnPFDetailRefresh);
        lifecycle.RegisterListener(AddonEvent.PreFinalize, "LookingForGroupDetail", OnPFDetailFinalize);
        lifecycle.RegisterListener(AddonEvent.PostSetup, "LookingForGroup", OnPFListSetup);
        lifecycle.RegisterListener(AddonEvent.PreFinalize, "LookingForGroup", OnPFListFinalize);

        Plugin.PartyFinderGui.ReceiveListing += OnReceiveListing;

        RegisterHooks();
    }

    public bool IsDetailOpen { get; private set; }

    public bool IsListOpen { get; private set; }

    public void Dispose()
    {
        CancelNameResolution();
        // Cancelled but not disposed, so a lookup still finishing can read its token without throwing.
        lifetimeCts.Cancel();

        // Left subscribed, the deferred teardown could fire on a disposed instance.
        Plugin.Framework.Update -= DeferredDetailTeardown;

        Plugin.PartyFinderGui.ReceiveListing -= OnReceiveListing;
        Plugin.AddonLifecycle.UnregisterListener(
            OnPFDetailSetup, OnPFDetailRefresh, OnPFDetailFinalize, OnPFListSetup, OnPFListFinalize);

        populateListingHook?.Dispose();

        ClearMembers();
    }

    public unsafe void RefreshListings()
    {
        if (!IsListOpen)
        {
            return;
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent != null)
        {
            agent->RequestListingsUpdate();
        }
    }

    private unsafe void RegisterHooks()
    {
        try
        {
            populateListingHook = Plugin.GameInteropProvider.HookFromAddress<AgentLookingForGroup.Delegates.PopulateListingData>(
                AgentLookingForGroup.Addresses.PopulateListingData.Value,
                PopulateListingDataDetour);
            populateListingHook.Enable();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PartyFinderManager] Failed to hook PopulateListingData.");
        }
    }

    private void OnPFListSetup(AddonEvent type, AddonArgs args)
    {
        IsListOpen = true;
    }

    private void OnPFListFinalize(AddonEvent type, AddonArgs args)
    {
        IsListOpen = false;
    }

    private void OnPFDetailSetup(AddonEvent type, AddonArgs args)
    {
        IsDetailOpen = true;

        plugin.BlacklistMonitor.Refresh();
        RefreshDetail();
    }

    private void OnPFDetailRefresh(AddonEvent type, AddonArgs args)
    {
        RefreshDetail();
    }

    private void OnPFDetailFinalize(AddonEvent type, AddonArgs args)
    {
        // Opening a listing while a detail pane is already open (e.g. a Party Finder link in chat) makes the game
        // set up the new pane before it finalizes the old one, so this finalize can be stale: tearing down here
        // would wipe the state just populated. Defer a frame and only tear down if no pane is on screen by then.
        Plugin.Framework.Update -= DeferredDetailTeardown;
        Plugin.Framework.Update += DeferredDetailTeardown;
    }

    private void DeferredDetailTeardown(IFramework framework)
    {
        Plugin.Framework.Update -= DeferredDetailTeardown;

        if (IsDetailAddonVisible())
        {
            Plugin.Log.Debug("[PartyFinderManager] Stale detail finalize ignored; a detail pane is still on screen.");
            return;
        }

        CancelNameResolution();

        IsDetailOpen = false;
        ClearMembers();
        currentDetailedPost = null;
        CurrentDutyId = 0;
        CurrentDutyName = string.Empty;
        IsHighEndDuty = false;

        plugin.CidCache.Save();
    }

    private static unsafe bool IsDetailAddonVisible()
    {
        var addonPtr = Plugin.GameGui.GetAddonByName("LookingForGroupDetail", 1);
        return !addonPtr.IsNull && ((AtkUnitBase*)addonPtr.Address)->IsVisible;
    }

    private void RefreshDetail()
    {
        ReadDutyNameFromAddon();
        DetectCurrentDuty();
        RefreshMembers();
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        var worldId = (ushort)listing.HomeWorld.RowId;
        plugin.CidCache.Set(listing.ContentId, listing.Name.TextValue, worldId, GetWorldName(worldId));
    }

    private unsafe void PopulateListingDataDetour(AgentLookingForGroup* thisPtr, AgentLookingForGroup.Detailed* listingData)
    {
        if (listingData != null)
        {
            currentDetailedPost = *listingData;
        }

        populateListingHook!.Original(thisPtr, listingData);
    }

    private static string GetWorldName(uint worldId)
    {
        return Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault(worldId)?.Name.ToString() ?? string.Empty;
    }
}
