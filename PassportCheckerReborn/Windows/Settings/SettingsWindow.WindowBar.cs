using Dalamud.Interface.Windowing;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private static readonly Vector2 DefaultSize = new(820f, 600f);

    private static readonly WindowSizeConstraints DefaultSizeConstraints = new()
    {
        MinimumSize = new Vector2(440, 360),
        MaximumSize = new Vector2(1600, 1400),
    };

    // Upstream also links its own Discord here; this Custom build's contact is on the About page instead, so its
    // issues aren't taken to upstream. Ko-fi goes to the original team, which the tooltip says.
    private static readonly M3WindowAction[] BarActions =
    [
        M3Support.KofiAction with { Tooltip = "Support the original developers on Ko-fi (The Combat Reborn Team, not this Custom version)" },
    ];

    protected override M3WindowAction[] WindowActions => BarActions;

    protected override void OnWindowAction(int index)
    {
        if (index >= 0 && index < BarActions.Length)
        {
            _ = M3Support.HandleWindowAction(BarActions[index]);
        }
    }
}
