using System;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    /// <summary>The text size steps offered on the Appearance page, and the default among them.</summary>
    private static readonly float[] TextScaleSteps = [1.0f, 1.1f, 1.2f, 1.35f];
    private const float DefaultTextScale = 1.1f;

    private const float ScaleStep = 0.05f;
    private const float MotionStepPercent = 5f;

    private static readonly M3ColorChoice[] AccentPresets = M3Appearance.AccentPresets("Blue", Configuration.DefaultAccentColor);

    private void DrawAppearancePage()
    {
        var cfg = Configuration;

        using (M3Card.Begin("appearance_language", "Language", FontAwesomeIcon.Language))
        {
            // Combo items aren't translated by the library.
            var names = Enum.GetNames<PluginLanguage>();
            var display = new string[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                display[i] = Loc.T(names[i]);
            }

            var current = (int)cfg.Language;
            if (M3Widgets.RowCombo("Language###pcr_language", ref current, display))
            {
                cfg.Language = (PluginLanguage)current;
                Loc.Language = cfg.Language;
                cfg.Save();
            }
        }

        // Upstream's M3Appearance.ThemeCard, drawn here so the text size keeps fixed steps: every size is a separate
        // font build with the full Hangul set, so a free slider would build a new one at every step dragged through.
        using (M3Card.Begin("appearance_theme", "Theme", FontAwesomeIcon.Palette,
                   subtitle: "Applies to every Passport Checker Reborn window."))
        {
            var accent = cfg.UiAccentColor;
            if (M3Widgets.RowColorChoices("Accent color", ref accent, AccentPresets,
                    "The whole color scheme is built from this one color. Pick a preset, or the last swatch for your own color."))
            {
                cfg.UiAccentColor = accent with { W = 1f };
                savePending = true;
            }

            var selected = Array.FindIndex(TextScaleSteps, step => MathF.Abs(step - cfg.UiTextScale) < 0.01f);
            var segments = new M3Segment[TextScaleSteps.Length];
            for (var i = 0; i < TextScaleSteps.Length; i++)
            {
                segments[i] = new($"{TextScaleSteps[i]:0.0#}x");
            }

            if (M3Widgets.RowSegmented("Text size###text_scale", ref selected, segments,
                    "Scales the text, on top of Dalamud's own font size."))
            {
                cfg.UiTextScale = TextScaleSteps[selected];
                cfg.Save();
            }

            // The UI library applies these between frames, not while a control is held.
            var element = cfg.UiElementScale;
            if (M3Widgets.RowDragFloat("Control size", ref element, 0.75f, 2f, "%.2fx",
                    "Scales buttons, switches, fields and the other controls.", step: ScaleStep))
            {
                cfg.UiElementScale = MathF.Round(element, 2);
                savePending = true;
            }

            var padding = cfg.UiPaddingScale;
            if (M3Widgets.RowDragFloat("Spacing", ref padding, 0.5f, 2f, "%.2fx",
                    "Scales the space around and between things, without resizing them.", step: ScaleStep))
            {
                cfg.UiPaddingScale = MathF.Round(padding, 2);
                savePending = true;
            }

            var reducedMotion = Plugin.PluginInterface.UiBuilder.ShouldUseReducedMotion;
            var motion = cfg.UiMotionScale * 100f;
            if (M3Widgets.RowDragFloat("Animation length", ref motion, 0f, 200f, "%.0f%%",
                    reducedMotion
                        ? "Dalamud's Reduced Motion setting is active, so animations are currently off."
                        : "How long animations take, such as folding a window or opening a card. 0% turns them off.",
                    step: MotionStepPercent, enabled: !reducedMotion))
            {
                cfg.UiMotionScale = MathF.Round(motion) / 100f;
                savePending = true;
            }

            var compact = cfg.UiCompactLayout;
            if (M3Widgets.RowSwitch("Compact layout", ref compact, "Tighter padding and shorter rows, so more fits on screen."))
            {
                cfg.UiCompactLayout = compact;
                cfg.Save();
            }

            var inline = cfg.UiInlineDescriptions;
            if (M3Widgets.RowSwitch("Inline descriptions", ref inline,
                    "Show each setting's description under its name. Turn it off to show descriptions on hover instead."))
            {
                cfg.UiInlineDescriptions = inline;
                cfg.Save();
            }

            var iconSidebar = cfg.UiIconSidebar;
            if (M3Widgets.RowSwitch("Icons-only sidebar", ref iconSidebar,
                    "Turn the sidebar into a narrow strip of icons. Hover an icon to see its name."))
            {
                cfg.UiIconSidebar = iconSidebar;
                cfg.Save();
            }

            var isDefault = MathF.Abs(cfg.UiTextScale - DefaultTextScale) < 0.01f
                && cfg is { UiElementScale: 1f, UiPaddingScale: 1f, UiMotionScale: 1f };
            if (M3Widgets.Button("##appearance_reset_sizes", "Reset sizes", M3ButtonStyle.Text, FontAwesomeIcon.Undo, enabled: !isDefault))
            {
                cfg.UiTextScale = DefaultTextScale;
                cfg.UiElementScale = 1f;
                cfg.UiPaddingScale = 1f;
                cfg.UiMotionScale = 1f;
                cfg.Save();
            }
        }

        _ = M3Appearance.WindowCard(this);
    }
}
