using Dalamud.Interface.Windowing;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

// The window's own controls, in place of a title bar; M3FoldWindow folds the window into them when minimized,
// leaving a pill that says PCR. Follows upstream's SettingsWindow.WindowBar (fab7161).
public partial class MainWindow
{
    private static readonly Vector2 DefaultSize = new(820f, 600f);

    private static readonly WindowSizeConstraints DefaultSizeConstraints = new()
    {
        MinimumSize = new Vector2(440, 360),
        MaximumSize = new Vector2(1600, 1400),
    };

    // Left to right ahead of minimize and close. They give way when the window is too narrow for them.
    // Built per frame so the tooltips follow the UI language. Upstream also links its own Discord here; this
    // Custom build's contact is on the About page instead, so users don't take its issues to upstream.
    protected override M3WindowAction[] WindowActions =>
    [
        new("##window_kofi", FontAwesomeIcon.MugHot, Loc.T("Support the original developers on Ko-fi (The Combat Reborn Team, not this Custom version)")),
    ];

    protected override void OnWindowAction(int index)
    {
        // Indices follow WindowActions.
        if (index == 0)
        {
            OpenUrl(KofiUrl);
        }
    }
}
