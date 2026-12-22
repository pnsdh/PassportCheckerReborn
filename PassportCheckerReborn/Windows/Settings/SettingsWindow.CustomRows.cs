using Dalamud.Interface.Utility.Raii;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

// Row helpers for this build's own settings (PlayerTrack, caches, overlay markers), which upstream's
// SettingsWindow.Rows.cs doesn't have. Labels and descriptions given to M3SettingRow / M3Widgets are translated
// by the library (M3Fork.Localize = Loc.T); text drawn here directly is translated by the caller.
public partial class SettingsWindow
{
    /// <summary>A count with a trailing Clear button. Returns true when the (enabled) button was clicked.</summary>
    private static bool CountButtonRow(string label, string? supporting, int count, string id, bool enabled, string tooltip)
    {
        const string clearLabel = "Clear";
        var s = M3.Scheme;
        var countText = count.ToString();
        var countSize = ImGui.CalcTextSize(countText);
        var buttonWidth = M3Widgets.ButtonWidth(FontAwesomeIcon.TrashAlt, clearLabel);
        var controlSize = new Vector2(countSize.X + M3.Space3 + buttonWidth, M3Widgets.ButtonHeight);

        var row = M3SettingRow.Begin(label, supporting, controlSize);
        var origin = row.ControlPosition;

        ImGui.SetCursorScreenPos(origin + new Vector2(0f, (controlSize.Y - countSize.Y) * 0.5f));
        using (ImRaii.PushColor(ImGuiCol.Text, M3.TextColor(s.OnSurfaceVariant)))
        {
            ImGui.TextUnformatted(countText);
        }

        ImGui.SetCursorScreenPos(origin + new Vector2(countSize.X + M3.Space3, 0f));
        var pressed = M3Widgets.Button(id, clearLabel, M3ButtonStyle.Danger, FontAwesomeIcon.TrashAlt, buttonWidth,
            enabled: enabled);

        // Shown while disabled too, since the tooltip is what explains how to enable it.
        M3Tooltip.Hovered(tooltip);

        M3SettingRow.End(row);
        return pressed && enabled;
    }

    /// <summary>A status line in a severity colour, with an optional muted detail line beneath.</summary>
    private static void StatusRow(string label, string? supporting, M3Severity severity)
    {
        var icon = severity switch
        {
            M3Severity.Success => FontAwesomeIcon.CheckCircle,
            M3Severity.Error => FontAwesomeIcon.TimesCircle,
            _ => FontAwesomeIcon.MinusCircle,
        };
        var color = severity == M3Severity.Neutral ? M3.Scheme.OnSurfaceVariant : M3.Severity(severity);
        var row = M3SettingRow.Begin(label, supporting, Vector2.Zero, labelColor: color, leadingIcon: icon);
        M3SettingRow.End(row);
    }

    /// <summary>One overlay marker next to what it means: a badge, or plain coloured text when <paramref name="asText"/>.</summary>
    private static void BadgeRow(string badge, Vector4 accent, string meaning, bool asText = false)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + RowInset);
        if (asText)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(M3.TextColor(accent), badge);
        }
        else
        {
            M3Badge.Draw(badge, accent);
        }

        ImGui.SameLine(0f, M3.Space2);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(meaning);
    }
}
