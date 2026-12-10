using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PassportCheckerReborn.Services;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Windows;

/// <summary>
/// An overlay window that shows FFLogs parse data for current party members,
/// attached to the in-game Party Members UI element (_PartyList) or as a free-floating window.
/// </summary>
public class PartyListWindow(PassportCheckerReborn plugin) : M3Window("Party Member Info##PFCheckerPartyList",
           ImGuiWindowFlags.NoTitleBar |
               ImGuiWindowFlags.NoResize |
               ImGuiWindowFlags.NoMove |
               ImGuiWindowFlags.NoScrollbar |
               ImGuiWindowFlags.AlwaysAutoResize), IDisposable
{
    private readonly PassportCheckerReborn plugin = plugin;

    /// <summary>Cached overlay size from the previous frame, used for Above positioning.</summary>
    private Vector2 lastFrameSize = new(310, 200);

    // Cached party member list
    private List<PartyMemberInfo> cachedPartyMembers = [];

    // Per-member FFLogs encounter cache (index → result)
    private Dictionary<int, EncounterParseResult?> fflogsCache = [];
    private bool fflogsBatchInProgress;

    // Per-member Tomestone info cache (index → character info)
    private Dictionary<int, TomestoneCharacterInfo?> tomestoneCache = [];
    private bool tomestoneBatchInProgress;

    // Duty selection for encounter-specific lookups
    private string[] dutyNames = [];
    private string[] dutyKeys = [];
    private int selectedDutyIndex;
    private string? selectedDutyName;
    private bool dutyListInitialized;

    // Tracks when party composition changes to re-fetch data
    private string lastPartyCompositionKey = string.Empty;

    // Width of the widest content last frame, which the header's hide button aligns to.
    private float lastContentWidth;

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    // M3Window pushes the theme (at M3Window.DefaultDensity) around this.
    protected override unsafe void PreDrawThemed()
    {
        // An overlay pinned or made click-through (e.g. from Dalamud's window menu) can't be undone from here.
        AllowPinning = false;
        AllowClickthrough = false;
        if (IsPinned || IsClickthrough)
        {
            IsPinned = false;
            IsClickthrough = false;
        }

        var position = plugin.Configuration.PartyListOverlayPosition;

        // For Unbound mode, make the window freely movable.
        if (position == PartyListOverlayPosition.Unbound)
        {
            Flags = ImGuiWindowFlags.NoTitleBar |
                    ImGuiWindowFlags.NoScrollbar |
                    ImGuiWindowFlags.AlwaysAutoResize;
            // Clear any previously set position so ImGui allows free movement.
            Position = null;
            return;
        }

        // All other modes: lock position/movement and snap to the party list addon.
        Flags = ImGuiWindowFlags.NoTitleBar |
                ImGuiWindowFlags.NoResize |
                ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.AlwaysAutoResize;

        // Position this window relative to the party list addon.
        // Try _PartyList first, then fall back to _CrossWorldPartyList for crossworld parties.
        if (TryPositionRelativeToAddon("_PartyList", position))
        {
            return;
        }

        if (TryPositionRelativeToAddon("_CrossWorldPartyList", position))
        {
            return;
        }
    }

    /// <summary>
    /// Attempts to position this window relative to the named addon.
    /// Returns <c>true</c> if the addon was found, visible, and the position was set.
    /// </summary>
    private unsafe bool TryPositionRelativeToAddon(string addonName, PartyListOverlayPosition position)
    {
        try
        {
            var addonPtr = PassportCheckerReborn.GameGui.GetAddonByName(addonName, 1);
            if (addonPtr.IsNull)
            {
                return false;
            }

            var addon = (AtkUnitBase*)addonPtr.Address;
            if (!addon->IsVisible)
            {
                return false;
            }

            var addonX = addon->X;
            var addonY = addon->Y;
            var addonWidth = addon->GetScaledWidth(true);
            var addonHeight = addon->GetScaledHeight(true);

            var vpPos = ImGui.GetMainViewport().Pos;

            float overlayX;
            float overlayY;

            switch (position)
            {
                case PartyListOverlayPosition.Left:
                    // Anchor the top-right corner of the overlay to the left edge of the addon
                    // so the window grows leftward and does not cover the party list.
                    var anchorX = vpPos.X + addonX - 10;
                    overlayY = vpPos.Y + addonY;

                    // Clamp so the left edge of the window (anchorX - windowWidth) stays on screen.
                    // Use the previous frame's size for estimation; falls back to a safe default on first frame.
                    var windowWidth = lastFrameSize.X;
                    var vpSize = ImGui.GetMainViewport().Size;
                    var minAnchorX = vpPos.X + windowWidth;
                    var maxAnchorX = vpPos.X + vpSize.X;
                    anchorX = Math.Clamp(anchorX, minAnchorX, maxAnchorX);

                    ImGui.SetNextWindowPos(new Vector2(anchorX, overlayY), ImGuiCond.Always, new Vector2(1f, 0f));
                    Position = null;
                    break;

                case PartyListOverlayPosition.Right:
                    overlayX = vpPos.X + addonX + addonWidth + 5;
                    overlayY = vpPos.Y + addonY;
                    Position = new Vector2(overlayX, overlayY);
                    break;

                case PartyListOverlayPosition.Above:
                    overlayX = vpPos.X + addonX;
                    overlayY = vpPos.Y + addonY - lastFrameSize.Y - 5;
                    if (overlayY < vpPos.Y)
                    {
                        overlayY = vpPos.Y; // Clamp to screen edge
                    }

                    Position = new Vector2(overlayX, overlayY);
                    break;

                case PartyListOverlayPosition.Below:
                    overlayX = vpPos.X + addonX;
                    overlayY = vpPos.Y + addonY + addonHeight + 5;
                    Position = new Vector2(overlayX, overlayY);
                    break;

                default:
                    return false;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public override void Draw()
    {
        // Body text follows the text size setting.
        using var bodyFont = ImRaii.PushFont(M3.Body);

        var cfg = plugin.Configuration;

        if (!cfg.ShowPartyListOverlay ||
            (!cfg.EnableFFLogsIntegrationOverlay && !cfg.EnableTomestoneIntegration))
        {
            IsOpen = false;
            return;
        }

        // Read current party members
        var partyMembers = ReadPartyMembers();
        if (partyMembers.Count == 0)
        {
            var partyListVisible = IsPartyListVisible();
            if (!partyListVisible)
            {
                IsOpen = false;
                return;
            }

            OverlayWidgets.EmptyState(FontAwesomeIcon.HourglassHalf, Loc.T("Waiting for party data…"));
            return;
        }

        // Build the duty name list once
        if (!dutyListInitialized)
        {
            InitializeDutyList();
            dutyListInitialized = true;
        }

        // Check if party composition changed
        var compositionKey = BuildCompositionKey(partyMembers);
        if (compositionKey != lastPartyCompositionKey)
        {
            lastPartyCompositionKey = compositionKey;
            cachedPartyMembers = partyMembers;
            fflogsCache = [];
            tomestoneCache = [];

            // Auto-fetch data for party members
            AutoFetchData(partyMembers, cfg);
        }

        var contentStartX = ImGui.GetCursorScreenPos().X;
        if (!DrawHeader(cfg, contentStartX, out var contentRight))
        {
            return;
        }

        ImGui.Dummy(new Vector2(0f, M3.Space1));

        // Draw party members in a table for proper grid layout
        contentRight = MathF.Max(contentRight, DrawPartyMemberTable(cachedPartyMembers, cfg));

        if (fflogsBatchInProgress || tomestoneBatchInProgress)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            var loadingText = fflogsBatchInProgress && tomestoneBatchInProgress
                ? Loc.T("Loading FFLogs & Tomestone data…")
                : fflogsBatchInProgress
                    ? Loc.T("Loading FFLogs data…")
                    : Loc.T("Loading Tomestone data…");
            OverlayWidgets.StatusLine(FontAwesomeIcon.HourglassHalf, loadingText);
            contentRight = MathF.Max(contentRight, ImGui.GetItemRectMax().X);
        }

        // ── Duty selection dropdown ─────────────────────────────────────────
        if (dutyNames.Length > 0)
        {
            ImGui.Dummy(new Vector2(0f, M3.Space1));
            if (DrawDutySelector(out var selectorRight))
            {
                // dutyKeys holds the internal English name for the selected display label.
                selectedDutyName = selectedDutyIndex > 0 && selectedDutyIndex < dutyKeys.Length
                    ? dutyKeys[selectedDutyIndex]
                    : null;
                // Re-fetch data with new duty selection
                fflogsCache = [];
                tomestoneCache = [];
                AutoFetchData(cachedPartyMembers, cfg);
            }

            contentRight = MathF.Max(contentRight, selectorRight);
        }

        // Floored so fractional global scales (e.g. 117%) can never nudge the button past the content
        // and grow the window by a sub-pixel each frame.
        lastContentWidth = MathF.Floor(contentRight - contentStartX);

        // Cache the window size for Above positioning on the next frame.
        lastFrameSize = ImGui.GetWindowSize();
    }

    /// <summary>
    /// The title row, with the hide button at its trailing edge. Returns false when the user hid the
    /// overlay. <paramref name="contentRight"/> receives the title's right edge, not the button's.
    /// </summary>
    private bool DrawHeader(Configuration cfg, float contentStartX, out float contentRight)
    {
        // Show the selected duty by its display label (localised), not its internal English key.
        var dutyName = selectedDutyName is not null && selectedDutyIndex > 0 && selectedDutyIndex < dutyNames.Length
            ? dutyNames[selectedDutyIndex]
            : GetEffectiveDutyName();
        OverlayWidgets.Header(FontAwesomeIcon.UserFriends, Loc.T("Party Members"), string.IsNullOrWhiteSpace(dutyName) ? null : dutyName);
        var headerMin = ImGui.GetItemRectMin();
        var headerMax = ImGui.GetItemRectMax();
        contentRight = headerMax.X;

        // Aligned to the widest content of the previous frame rather than the window edge: this window
        // auto-resizes, so anchoring to its edge would stop it ever shrinking.
        var buttonSize = M3.FitText(26f, 4f);
        ImGui.SameLine();
        var buttonX = MathF.Max(ImGui.GetCursorScreenPos().X, contentStartX + lastContentWidth - buttonSize);
        ImGui.SetCursorScreenPos(new Vector2(buttonX, headerMin.Y + ((headerMax.Y - headerMin.Y - buttonSize) * 0.5f)));

        if (M3Widgets.IconButton("##hide_party_overlay", FontAwesomeIcon.EyeSlash,
                Loc.T("Hide the party list overlay. Turn it back on in settings or with /pcrparty."), diameter: buttonSize))
        {
            cfg.ShowPartyListOverlay = false;
            cfg.Save();
            IsOpen = false;
            return false;
        }

        return true;
    }

    /// <summary>The duty picker for encounter-specific lookups. Returns true when the selection changed.</summary>
    private bool DrawDutySelector(out float right)
    {
        var label = Loc.T("Duty");
        var width = 320f * M3.Scale;
        var start = ImGui.GetCursorScreenPos();
        var labelSize = ImGui.CalcTextSize(label);

        ImGui.GetWindowDrawList().AddText(
            new Vector2(start.X, start.Y + ((M3Widgets.ComboHeight - labelSize.Y) * 0.5f)),
            M3.U32(OverlayWidgets.Muted), label);

        var comboX = start.X + labelSize.X + M3.Space2;
        ImGui.SetCursorScreenPos(new Vector2(comboX, start.Y));
        right = comboX + width;
        return M3Widgets.Combo("##party_duty_select", ref selectedDutyIndex, dutyNames, width);
    }

    /// <summary>
    /// Draws the member table and returns the right edge of its widest cell content. This is measured
    /// from the cells rather than the table's item rect, because ImGui clips that rect to the window's
    /// previous size, and feeding it back into the header layout made the auto-resizing window oscillate.
    /// </summary>
    private float DrawPartyMemberTable(List<PartyMemberInfo> members, Configuration cfg)
    {
        var right = 0f;
        if (members.Count == 0)
        {
            return right;
        }

        var hasTomestone = cfg.EnableTomestoneIntegration && !string.IsNullOrEmpty(cfg.TomestoneApiKey);
        var hasFFLogs = cfg.EnableFFLogsIntegrationOverlay && !string.IsNullOrEmpty(cfg.FFLogsClientId) && !string.IsNullOrEmpty(cfg.FFLogsClientSecret);
        var columnCount = 1 + (hasTomestone ? 1 : 0) + (hasFFLogs ? 1 : 0);

        if (!ImGui.BeginTable("##PartyMemberTable", columnCount, OverlayWidgets.TableFlags))
        {
            return right;
        }

        // Setup columns
        ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthFixed);
        if (hasTomestone)
        {
            ImGui.TableSetupColumn("Tomestone", ImGuiTableColumnFlags.WidthFixed);
        }

        if (hasFFLogs)
        {
            ImGui.TableSetupColumn("FFLogs", ImGuiTableColumnFlags.WidthFixed);
        }

        OverlayWidgets.BeginHeaderRow();
        OverlayWidgets.HeaderCell(Loc.T("Name"));
        if (hasTomestone)
        {
            OverlayWidgets.HeaderCell("Tomestone");
        }

        if (hasFFLogs)
        {
            OverlayWidgets.HeaderCell("FFLogs");
        }

        right = ImGui.GetItemRectMax().X;

        // Draw each party member row; the last item of a row sits in the rightmost column.
        for (var i = 0; i < members.Count; i++)
        {
            DrawPartyMemberRow(members[i], i, cfg, hasTomestone, hasFFLogs);
            right = MathF.Max(right, ImGui.GetItemRectMax().X);
        }

        ImGui.EndTable();
        return right;
    }

    private void DrawPartyMemberRow(PartyMemberInfo member, int index, Configuration cfg, bool hasTomestone, bool hasFFLogs)
    {
        using var id = ImRaii.PushId($"party_{index}");
        ImGui.TableNextRow();

        // ── Player column: job icon + name ───────────────────────────────────
        ImGui.TableNextColumn();
        if (cfg.ShowPartyJobIcons)
        {
            OverlayWidgets.JobIcon(member.JobAbbreviation);
            ImGui.SameLine();
        }

        // Linked to the FFLogs character page (Tomestone has no KR data); built from name + world, no API call.
        var fflogsUrl = string.IsNullOrEmpty(member.World) ? null : FFLogsService.GetCharacterPageUrl(member.Name, member.World);
        if (fflogsUrl is null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(string.IsNullOrEmpty(member.World) ? member.Name : $"{member.Name}@{member.World}");
        }
        else
        {
            OverlayWidgets.LinkText($"{member.Name}@{member.World}", fflogsUrl, tooltip: Loc.T("Click to open FFLogs page"));
        }

        // ── Tomestone data column ────────────────────────────────────────────
        if (hasTomestone)
        {
            ImGui.TableNextColumn();
            if (tomestoneCache.TryGetValue(index, out var cachedTs))
            {
                OverlayWidgets.TomestoneCell(cachedTs);
            }
            else
            {
                OverlayWidgets.Pending();
            }
        }

        // ── FFLogs data column ───────────────────────────────────────────────
        if (hasFFLogs)
        {
            ImGui.TableNextColumn();
            if (fflogsCache.TryGetValue(index, out var cachedFf))
            {
                OverlayWidgets.FFLogsCell(cachedFf, member);
            }
            else
            {
                OverlayWidgets.Pending();
            }
        }
    }

    /// <summary>
    /// Reads party members from the Dalamud IPartyList service, falling back to
    /// <see cref="InfoProxyCrossRealm"/> for crossworld parties when IPartyList is empty.
    /// </summary>
    private List<PartyMemberInfo> ReadPartyMembers()
    {
        var result = new List<PartyMemberInfo>();

        try
        {
            var partyList = PassportCheckerReborn.PartyList;
            if (partyList != null && partyList.Length > 0)
            {
                for (var i = 0; i < partyList.Length; i++)
                {
                    var member = partyList[i];
                    if (member == null)
                    {
                        continue;
                    }

                    var name = member.Name.TextValue;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var world = member.World.ValueNullable?.Name.ToString() ?? string.Empty;
                    var worldId = member.World.RowId;
                    var classJob = member.ClassJob.ValueNullable;
                    var jobAbbreviation = classJob?.Abbreviation.ToString() ?? "???";
                    var contentId = member.ContentId;

                    // Add to CidCache if we have a valid ContentId
                    if (contentId != 0 && !string.IsNullOrEmpty(world))
                    {
                        plugin.CidCache.Set(contentId, name, (ushort)worldId, world);
                    }

                    result.Add(new PartyMemberInfo(name, world, jobAbbreviation, contentId, false, (ushort)worldId));
                }

                return result;
            }

            // Fallback: read from InfoProxyCrossRealm for crossworld parties
            result = ReadCrossRealmPartyMembers();
        }
        catch (Exception)
        {
        }

        return result;
    }

    /// <summary>
    /// Reads party members from <see cref="InfoProxyCrossRealm"/> when in a crossworld party.
    /// This provides member data (including ContentId) even when <see cref="Dalamud.Plugin.Services.IPartyList"/> hasn't populated.
    /// </summary>
    private unsafe List<PartyMemberInfo> ReadCrossRealmPartyMembers()
    {
        var result = new List<PartyMemberInfo>();
        try
        {
            var cwProxy = InfoProxyCrossRealm.Instance();
            if (cwProxy == null || !cwProxy->IsInCrossRealmParty)
            {
                return result;
            }

            var worldSheet = PassportCheckerReborn.DataManager.GetExcelSheet<World>();
            var classJobSheet = PassportCheckerReborn.DataManager.GetExcelSheet<ClassJob>();

            var localIndex = cwProxy->LocalPlayerGroupIndex;
            var memberCount = InfoProxyCrossRealm.GetGroupMemberCount(localIndex);
            for (var i = 0; i < memberCount; i++)
            {
                var memberPtr = InfoProxyCrossRealm.GetGroupMember((uint)i, localIndex);
                if (memberPtr == null)
                {
                    continue;
                }

                var member = *memberPtr;
                if (member.HomeWorld == -1 || string.IsNullOrEmpty(member.NameString))
                {
                    continue;
                }

                var worldName = worldSheet?.GetRowOrDefault((uint)member.HomeWorld)?.Name.ToString()
                    ?? string.Empty;
                var jobAbbreviation = classJobSheet?.GetRowOrDefault(member.ClassJobId)?.Abbreviation.ToString()
                    ?? "???";
                var contentId = member.ContentId;

                // Add to CidCache if we have a valid ContentId
                if (contentId != 0 && !string.IsNullOrEmpty(worldName))
                {
                    plugin.CidCache.Set(contentId, member.NameString, (ushort)member.HomeWorld, worldName);
                }

                result.Add(new PartyMemberInfo(member.NameString, worldName, jobAbbreviation, contentId, false, (ushort)member.HomeWorld));
            }
        }
        catch (Exception)
        {
        }

        return result;
    }

    /// <summary>
    /// Checks whether the party list addon (<c>_PartyList</c>) or crossworld party list
    /// addon (<c>_CrossWorldPartyList</c>) is currently visible.
    /// </summary>
    internal static unsafe bool IsPartyListVisible()
    {
        try
        {
            var addonPtr = PassportCheckerReborn.GameGui.GetAddonByName("_PartyList", 1);
            if (!addonPtr.IsNull)
            {
                var addon = (AtkUnitBase*)addonPtr.Address;
                if (addon->IsVisible)
                {
                    return true;
                }
            }

            // Fallback: check the crossworld party list addon
            var cwAddonPtr = PassportCheckerReborn.GameGui.GetAddonByName("_CrossWorldPartyList", 1);
            if (!cwAddonPtr.IsNull)
            {
                var cwAddon = (AtkUnitBase*)cwAddonPtr.Address;
                if (cwAddon->IsVisible)
                {
                    return true;
                }
            }

        }
        catch
        {
            // Ignore addon access failures
        }

        return false;
    }

    private static string BuildCompositionKey(List<PartyMemberInfo> members)
    {
        var parts = new List<string>();
        foreach (var m in members)
        {
            parts.Add($"{m.Name}@{m.World}:{m.JobAbbreviation}");
        }

        parts.Sort();
        return string.Join("|", parts);
    }

    /// <summary>
    /// Initializes the duty name dropdown list from both FFLogs and Tomestone duty maps.
    /// </summary>
    private void InitializeDutyList()
    {
        // Each option: internal Key = English duty name (used for FFLogs/Tomestone lookups),
        // display Label = the game's localised name resolved from the DutyId (Korean on KR, etc.).
        var options = new List<(string Label, string Key)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (dutyId, name) in FFLogsService.GetSupportedDuties())
        {
            if (!seen.Add(name))
            {
                continue;
            }

            var localized = PartyFinderManager.GetDutyNameFromId(dutyId);
            options.Add((string.IsNullOrWhiteSpace(localized) ? name : localized, name));
        }

        // Tomestone duties have no DutyId in our data, so they fall back to their English name.
        // Skip them entirely on the KR client, where Tomestone is unavailable.
        if (!PassportCheckerReborn.IsKoreanClient)
        {
            foreach (var name in TomestoneService.GetAllSupportedDutyNames())
            {
                if (seen.Add(name))
                {
                    options.Add((name, name));
                }
            }
        }

        options.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
        options.Insert(0, (Loc.T("(None)"), string.Empty));

        dutyNames = new string[options.Count];
        dutyKeys = new string[options.Count];
        for (var i = 0; i < options.Count; i++)
        {
            dutyNames[i] = options[i].Label;
            dutyKeys[i] = options[i].Key;
        }

        selectedDutyIndex = 0;
        selectedDutyName = null;
    }

    /// <summary>
    /// Auto-fetches FFLogs and/or Tomestone data for the given party members.
    /// Uses the selected duty name from the dropdown, falling back to the PF
    /// current duty name.
    /// </summary>
    private void AutoFetchData(List<PartyMemberInfo> members, Configuration cfg)
    {
        if (members.Count == 0)
        {
            return;
        }

        if (cfg.EnableFFLogsIntegrationOverlay && !string.IsNullOrEmpty(cfg.FFLogsClientId) && !string.IsNullOrEmpty(cfg.FFLogsClientSecret))
        {
            fflogsBatchInProgress = true;
            _ = FetchFFLogsDataAsync(members);
        }

        if (cfg.EnableTomestoneIntegration && !string.IsNullOrEmpty(cfg.TomestoneApiKey))
        {
            tomestoneBatchInProgress = true;
            _ = FetchTomestoneDataAsync(members);
        }
    }

    /// <summary>
    /// Returns the effective duty name to use for lookups: the dropdown selection
    /// if one is chosen, otherwise the PF detail's current duty name.
    /// </summary>
    private string? GetEffectiveDutyName()
        => selectedDutyName ?? plugin.PartyFinderManager.CurrentDutyName;

    /// <summary>
    /// Returns the effective duty identifier for FFLogs.
    /// </summary>
    private (uint DutyId, string? DutyName) GetEffectiveDutyForFflogs()
        => selectedDutyName is not null
            ? (0, selectedDutyName)
            : (plugin.PartyFinderManager.CurrentDutyId, plugin.PartyFinderManager.CurrentDutyName);

    /// <summary>
    /// Fetches FFLogs data for all party members.
    /// Uses the selected duty name or the PF overlay's current duty name for
    /// encounter-specific queries, falling back to general zone parse.
    /// </summary>
    private async Task FetchFFLogsDataAsync(List<PartyMemberInfo> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        try
        {
            var tempCache = new Dictionary<int, EncounterParseResult?>();

            // Try to get encounter data if a duty is detected
            var (dutyId, dutyName) = GetEffectiveDutyForFflogs();
            var encounterIds = FFLogsService.GetEncounterIdsForDuty(dutyId, dutyName);

            if (encounterIds.HasValue)
            {
                var memberData = new List<(string Name, string World, string JobAbbreviation)>();
                for (var i = 0; i < members.Count; i++)
                {
                    memberData.Add((members[i].Name, members[i].World, members[i].JobAbbreviation));
                }

                // Aggregates P1/P2 and, for Ultimates, kills/parses across every expansion's listing.
                var results = await plugin.FFLogsService.GetDutyEncounterDataForAllAsync(
                    memberData, dutyId, dutyName);

                foreach (var (index, result) in results)
                {
                    tempCache[index] = result;
                }

                for (var i = 0; i < members.Count; i++)
                {
                    if (!tempCache.ContainsKey(i))
                    {
                        tempCache[i] = new EncounterParseResult(false, true, 0, null, null);
                    }
                }
            }
            else
            {
                // Fallback: batched general zone parse in one request.
                var memberData = new List<(string Name, string World, string JobAbbreviation)>();
                for (var i = 0; i < members.Count; i++)
                {
                    memberData.Add((members[i].Name, members[i].World, members[i].JobAbbreviation));
                }

                var averages = await plugin.FFLogsService.GetZoneAveragesForAllAsync(memberData);
                for (var i = 0; i < members.Count; i++)
                {
                    tempCache[i] = averages.TryGetValue(i, out var r)
                        ? r
                        : new EncounterParseResult(false, false, 0, null, null);
                }
            }

            fflogsCache = tempCache;
        }
        catch (Exception ex)
        {
            PassportCheckerReborn.Log.Warning(ex, "[PartyListWindow] FFLogs batch lookup failed.");
        }
        finally
        {
            fflogsBatchInProgress = false;
        }
    }

    /// <summary>
    /// Fetches Tomestone character info for all party members in a batch.
    /// Uses the selected duty name from the dropdown for encounter-specific data.
    /// </summary>
    private async Task FetchTomestoneDataAsync(List<PartyMemberInfo> members)
    {
        try
        {
            var tempCache = new Dictionary<int, TomestoneCharacterInfo?>();
            var dutyName = GetEffectiveDutyName();

            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                try
                {
                    var info = await plugin.TomestoneService.GetCharacterInfoAsync(
                        member.Name, member.World, dutyName);
                    tempCache[i] = info;
                }
                catch (Exception ex)
                {
                    PassportCheckerReborn.Log.Warning(ex,
                        $"[PartyListWindow] Tomestone lookup failed for {member.Name}@{member.World}");
                    tempCache[i] = null;
                }
            }

            tomestoneCache = tempCache;
        }
        catch (Exception ex)
        {
            PassportCheckerReborn.Log.Warning(ex, "[PartyListWindow] Tomestone batch lookup failed.");
        }
        finally
        {
            tomestoneBatchInProgress = false;
        }
    }
}
