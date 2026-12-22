using PassportCheckerReborn.Config;
using System;

namespace PassportCheckerReborn.Windows;

// Fork: rows for this build's own settings, whose description depends on more than the setting itself.
internal static partial class SettingRows
{
    /// <summary>A switch with <paramref name="supporting"/> (already translated) as its description.</summary>
    public static void Switch(ConfigSetting<bool> setting, string supporting)
    {
        Row(setting, 0, static (ConfigSetting<bool> s, int _, string? description, bool on, ref bool value) =>
            M3Widgets.RowSwitch(s.RowLabel, ref value, description, on), supporting: supporting);
    }

    /// <summary>One segment per value of <typeparamref name="T"/>, in its order.</summary>
    public static void Segmented<T>(ConfigSetting<T> setting, M3Segment[] segments, string supporting) where T : struct, Enum
    {
        Row(setting, segments, static (ConfigSetting<T> s, M3Segment[] choices, string? description, bool on, ref T value) =>
        {
            var values = Enum.GetValues<T>();
            var index = Array.IndexOf(values, value);
            if (!M3Widgets.RowSegmented(s.RowLabel, ref index, M3Localization.T(choices), description, on))
            {
                return false;
            }

            value = values[index];
            return true;
        }, supporting: supporting);
    }
}
