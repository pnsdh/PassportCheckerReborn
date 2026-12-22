using System;
using System.Collections.Generic;
using System.Threading;

namespace PassportCheckerReborn.Config;

public static class ConfigProblems
{
    // Fork: kept untranslated, since the language is only known once the settings are loaded; Take translates them.
    private static readonly List<FormattableString> Problems = [];
    private static int count;

    public static void Report(FormattableString problem)
    {
        Plugin.Log.Warning($"[Config] {problem}");
        lock (Problems)
        {
            Problems.Add(problem);
            Volatile.Write(ref count, Problems.Count);
        }
    }

    public static string? Take()
    {
        if (Volatile.Read(ref count) == 0)
        {
            return null;
        }

        lock (Problems)
        {
            var text = string.Join("\n", Problems.ConvertAll(Loc.F));
            Problems.Clear();
            Volatile.Write(ref count, 0);
            return text;
        }
    }
}
