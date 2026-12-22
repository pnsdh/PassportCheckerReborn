using PassportCheckerReborn.Integrations.Tomestone;

namespace PassportCheckerReborn.Windows;

internal static partial class OverlayWidgets
{
    public static void TomestoneCell(TomestoneCharacterInfo? info)
    {
        var s = M3.Scheme;
        ImGui.AlignTextToFramePadding();

        if (info == null)
        {
            MutedText(Loc.T("Character Unavailable"));
            return;
        }

        if (info.NotFound)
        {
            MutedText(Loc.T("Character Not Found"));
            return;
        }

        if (info.TotalClears > 0)
        {
            ImGui.TextColored(M3.TextColor(s.Success), string.IsNullOrWhiteSpace(info.CompletionWeek) ? Loc.T("Cleared") : string.Format(Loc.T("Cleared ({0})"), info.CompletionWeek));

            if (info.BestPercent.HasValue)
            {
                ImGui.SameLine();
                ImGui.TextColored(M3.TextColor(s.Success), string.Format(Loc.T("Best: {0}%"), info.BestPercent.Value.ToString("F0")));
            }
        }
        else if (!string.IsNullOrWhiteSpace(info.ProgPoint))
        {
            ImGui.TextColored(M3.TextColor(s.Warning), string.IsNullOrWhiteSpace(info.DisplayPercent) ? info.ProgPoint : $"{info.ProgPoint} ({info.DisplayPercent})");
        }
        else if (info.BestPercent.HasValue)
        {
            ImGui.TextColored(M3.TextColor(s.Warning), string.Format(Loc.T("Best: {0}%"), info.BestPercent.Value.ToString("F0")));
        }
        else if (info.ActivityHidden)
        {
            MutedText(Loc.T("Activity Hidden"));
            return;
        }
        else if (info.LookupFailed)
        {
            MutedText(Loc.T("Lookup Failed"));
            return;
        }
        else
        {
            MutedText(Loc.T("No Logs"));
            return;
        }

        if (info.LookupFailed)
        {
            ImGui.SameLine();
            MutedText(Loc.T("Partial"));
        }
    }
}
