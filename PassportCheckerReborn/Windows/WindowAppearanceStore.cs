using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;

namespace PassportCheckerReborn.Windows;

/// <summary>
/// Keeps each fold window's opacity and background blur (set from its options menu or the Appearance page) in the
/// configuration, keyed by the window's stable "###id", so they survive a restart. From upstream (27dbf97).
/// </summary>
internal sealed class WindowAppearanceStore
{
    private readonly Dictionary<string, (float? Opacity, float? Blur)> known = [];

    /// <summary>
    /// Applies the stored values to windows seen for the first time, and records changes made since.
    /// Returns true when the stored values changed and need saving.
    /// </summary>
    public bool Sync(WindowSystem windowSystem, Dictionary<string, float> opacities, Dictionary<string, float> blurs)
    {
        var changed = false;
        foreach (var window in windowSystem.Windows)
        {
            if (window is not M3FoldWindow fold)
            {
                continue;
            }

            var id = StableId(window.WindowName);
            if (!known.TryGetValue(id, out var last))
            {
                fold.WindowOpacity = opacities.TryGetValue(id, out var opacity) ? M3Appearance.NormalizeOpacity(opacity) : null;
                fold.BackgroundBlur = blurs.TryGetValue(id, out var blur) ? M3Appearance.NormalizeBlur(blur) : null;
                known[id] = (fold.WindowOpacity, fold.BackgroundBlur);
                continue;
            }

            var current = (fold.WindowOpacity, fold.BackgroundBlur);
            if (current == last)
            {
                continue;
            }

            known[id] = current;
            Store(opacities, id, M3Appearance.NormalizeOpacity(current.WindowOpacity));
            Store(blurs, id, M3Appearance.NormalizeBlur(current.BackgroundBlur));
            changed = true;
        }

        return changed;
    }

    public static Dictionary<string, float> NormalizeOpacities(Dictionary<string, float>? values)
        => Normalize(values, M3Appearance.NormalizeOpacity);

    public static Dictionary<string, float> NormalizeBlurs(Dictionary<string, float>? values)
        => Normalize(values, M3Appearance.NormalizeBlur);

    private static Dictionary<string, float> Normalize(Dictionary<string, float>? values, Func<float?, float?> normalize)
    {
        var result = new Dictionary<string, float>();
        if (values == null)
        {
            return result;
        }

        foreach (var (id, value) in values)
        {
            if (!string.IsNullOrEmpty(id) && normalize(value) is { } normalized)
            {
                result[id] = normalized;
            }
        }

        return result;
    }

    private static void Store(Dictionary<string, float> values, string id, float? value)
    {
        if (value is { } stored)
        {
            values[id] = stored;
        }
        else
        {
            values.Remove(id);
        }
    }

    private static string StableId(string windowName)
    {
        var index = windowName.IndexOf("###", StringComparison.Ordinal);
        return index >= 0 ? windowName[(index + 3)..] : windowName;
    }
}
