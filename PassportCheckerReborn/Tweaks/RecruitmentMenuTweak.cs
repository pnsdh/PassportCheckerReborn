using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;

namespace PassportCheckerReborn.Tweaks;

public sealed class RecruitmentMenuTweak : IDisposable
{
    private const ushort ViewRecruitmentPrefixColor = 37;

    public RecruitmentMenuTweak()
    {
        ApplySetting();
    }

    public void Dispose()
    {
        Plugin.ContextMenu.OnMenuOpened -= OnContextMenuOpened;
    }

    public void ApplySetting()
    {
        Plugin.ContextMenu.OnMenuOpened -= OnContextMenuOpened;
        if (Plugin.Configuration.RightClickPlayerNameForRecruitment3)
        {
            Plugin.ContextMenu.OnMenuOpened += OnContextMenuOpened;
        }
    }

    private void OnContextMenuOpened(IMenuOpenedArgs args)
    {
        if (args.Target is not MenuTargetDefault { TargetContentId: not 0 })
        {
            return;
        }

        args.AddMenuItem(new MenuItem
        {
            Name = new SeStringBuilder().AddText(Loc.T("View Recruitment")).Build(),
            PrefixChar = 'P',
            PrefixColor = ViewRecruitmentPrefixColor,
            OnClicked = OnViewRecruitmentClicked,
            IsEnabled = true,
        });
    }

    private unsafe void OnViewRecruitmentClicked(IMenuItemClickedArgs args)
    {
        if (args.Target is not MenuTargetDefault { TargetContentId: not 0 } target)
        {
            return;
        }

        try
        {
            // Resolved by signature at load; if a game update broke that, calling it would jump to address 0.
            var agent = AgentLookingForGroup.Instance();
            if (agent == null
                || AgentLookingForGroup.Addresses.OpenListingByContentId.Value == 0
                || !agent->OpenListingByContentId(target.TargetContentId))
            {
                Plugin.ChatGui.Print($"[PassportChecker] {Loc.T("Unable to request this player's Party Finder listing.")}");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[RecruitmentMenuTweak] View Recruitment failed.");
        }
    }
}
