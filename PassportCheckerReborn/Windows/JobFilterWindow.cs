using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public class JobFilterWindow(Plugin plugin) : M3Window("PF Job Filter##PFCheckerJobFilter",
           ImGuiWindowFlags.NoTitleBar |
               ImGuiWindowFlags.NoResize |
               ImGuiWindowFlags.NoMove |
               ImGuiWindowFlags.NoScrollbar |
               ImGuiWindowFlags.NoFocusOnAppearing |
               ImGuiWindowFlags.AlwaysAutoResize)
{
    private const float AddonGap = 4f;

    private readonly Plugin plugin = plugin;

    private Vector2 addonPosition;
    private float addonHeight;

    private Vector2 lastWindowSize;

    public override unsafe bool DrawConditions()
    {
        var addonPtr = Plugin.GameGui.GetAddonByName("LookingForGroup", 1);
        if (addonPtr.IsNull)
        {
            return false;
        }

        var addon = (AtkUnitBase*)addonPtr.Address;
        if (!addon->IsVisible)
        {
            return false;
        }

        addonPosition = ImGui.GetMainViewport().Pos + new Vector2(addon->X, addon->Y);
        addonHeight = addon->GetScaledHeight(true);
        return true;
    }

    protected override void PreDrawThemed()
    {
        AllowPinning = false;
        AllowClickthrough = false;
        IsPinned = false;
        IsClickthrough = false;

        var gap = AddonGap * M3.Scale;
        var above = addonPosition.Y - gap;
        if (above - lastWindowSize.Y >= ImGui.GetMainViewport().Pos.Y)
        {
            ImGui.SetNextWindowPos(new Vector2(addonPosition.X, above), ImGuiCond.Always, new Vector2(0f, 1f));
        }
        else
        {
            ImGui.SetNextWindowPos(new Vector2(addonPosition.X, addonPosition.Y + addonHeight + gap), ImGuiCond.Always);
        }
    }

    public override void Draw()
    {
        var jobFilter = plugin.JobFilter;
        var job = jobFilter.JobAbbreviation;
        var active = jobFilter.Active;

        var label = job == null ? Loc.T("Job filter")
            : active ? string.Format(Loc.T("Open {0} slots only"), job)
            : string.Format(Loc.T("Filter for {0}"), job);
        var tooltip = job == null ? Loc.T("Switch to a combat class or job to filter listings.")
            : active ? string.Format(Loc.T("Hiding high-end duty listings with no open slot for {0}. Click to show them again."), job)
            : string.Format(Loc.T("Hide high-end duty listings with no open slot for {0}."), job);

        if (M3Widgets.Chip("##pcr_job_filter", label, active, FontAwesomeIcon.Filter, tooltip) && (job != null || active))
        {
            jobFilter.Toggle();
        }

        lastWindowSize = ImGui.GetWindowSize();
    }
}
