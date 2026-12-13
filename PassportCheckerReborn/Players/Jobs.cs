using System;
using System.Collections.Generic;
using ClassJob = Lumina.Excel.Sheets.ClassJob;

namespace PassportCheckerReborn.Players;

/// <summary>
/// Job lookups: the game icon for any ClassJob abbreviation, and the FFXIV job ↔ FFLogs spec mapping.
/// </summary>
internal static class Jobs
{
    // Job icon for every ClassJob abbreviation, not just the combat jobs FFLogs knows: Blue Mage, crafters,
    // gatherers and base classes too. Members' abbreviations come from this same sheet (in the client language),
    // so they map back to their row; the game's job icons are 62100 + the ClassJob row id.
    private static readonly Lazy<Dictionary<string, uint>> ClassJobIconIds = new(() =>
    {
        var ids = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var sheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        foreach (var row in sheet)
        {
            var abbreviation = row.Abbreviation.ToString();
            if (row.RowId > 0 && !string.IsNullOrWhiteSpace(abbreviation))
            {
                ids.TryAdd(abbreviation, 62100 + row.RowId);
            }
        }

        return ids;
    });

    /// <summary>The game icon ID for a ClassJob abbreviation (any job or class), or <c>null</c> if unknown.</summary>
    public static uint? GetIconId(string? jobAbbreviation)
    {
        if (string.IsNullOrWhiteSpace(jobAbbreviation))
        {
            return null;
        }

        return ClassJobIconIds.Value.TryGetValue(jobAbbreviation, out var iconId) ? iconId : null;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Job abbreviation ↔ FFLogs spec mapping
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Maps FFXIV job abbreviations to FFLogs spec names.</summary>
    private static readonly Dictionary<string, string> JobAbbrevToSpec = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PLD"] = "Paladin", ["WAR"] = "Warrior", ["DRK"] = "DarkKnight", ["GNB"] = "Gunbreaker",
        ["WHM"] = "WhiteMage", ["SCH"] = "Scholar", ["AST"] = "Astrologian", ["SGE"] = "Sage",
        ["MNK"] = "Monk", ["DRG"] = "Dragoon", ["NIN"] = "Ninja", ["SAM"] = "Samurai",
        ["RPR"] = "Reaper", ["VPR"] = "Viper",
        ["BRD"] = "Bard", ["MCH"] = "Machinist", ["DNC"] = "Dancer",
        ["BLM"] = "BlackMage", ["SMN"] = "Summoner", ["RDM"] = "RedMage", ["PCT"] = "Pictomancer",
    };

    /// <summary>Maps FFLogs spec names to FFXIV job abbreviations.</summary>
    private static readonly Dictionary<string, string> SpecToJobAbbrev = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Paladin"] = "PLD", ["Warrior"] = "WAR", ["DarkKnight"] = "DRK", ["Gunbreaker"] = "GNB",
        ["WhiteMage"] = "WHM", ["Scholar"] = "SCH", ["Astrologian"] = "AST", ["Sage"] = "SGE",
        ["Monk"] = "MNK", ["Dragoon"] = "DRG", ["Ninja"] = "NIN", ["Samurai"] = "SAM",
        ["Reaper"] = "RPR", ["Viper"] = "VPR",
        ["Bard"] = "BRD", ["Machinist"] = "MCH", ["Dancer"] = "DNC",
        ["BlackMage"] = "BLM", ["Summoner"] = "SMN", ["RedMage"] = "RDM", ["Pictomancer"] = "PCT",
    };

    /// <summary>Maps FFLogs spec names to FFXIV game icon IDs (62100 + ClassJob RowId).</summary>
    private static readonly Dictionary<string, uint> SpecToJobIconId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Paladin"] = 62119, ["Warrior"] = 62121, ["DarkKnight"] = 62132, ["Gunbreaker"] = 62137,
        ["WhiteMage"] = 62124, ["Scholar"] = 62128, ["Astrologian"] = 62133, ["Sage"] = 62140,
        ["Monk"] = 62120, ["Dragoon"] = 62122, ["Ninja"] = 62130, ["Samurai"] = 62134,
        ["Reaper"] = 62139, ["Viper"] = 62141,
        ["Bard"] = 62123, ["Machinist"] = 62131, ["Dancer"] = 62138,
        ["BlackMage"] = 62125, ["Summoner"] = 62127, ["RedMage"] = 62135, ["Pictomancer"] = 62142,
    };

    /// <summary>
    /// Resolves a player's current FFXIV job abbreviation to the FFLogs spec name.
    /// Returns <c>null</c> if the abbreviation is unknown.
    /// </summary>
    public static string? GetFFLogsSpec(string jobAbbreviation)
    {
        if (string.IsNullOrWhiteSpace(jobAbbreviation))
        {
            return null;
        }

        return JobAbbrevToSpec.GetValueOrDefault(jobAbbreviation!);
    }

    /// <summary>
    /// Resolves an FFLogs spec name to the FFXIV job abbreviation.
    /// Returns <c>null</c> if the spec is unknown.
    /// </summary>
    public static string? FromFFLogsSpec(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            return null;
        }

        return SpecToJobAbbrev.GetValueOrDefault(spec!);
    }

    /// <summary>
    /// Returns the game icon ID for a given FFLogs spec name, or <c>null</c> if unknown.
    /// </summary>
    public static uint? GetIconIdForFFLogsSpec(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            return null;
        }

        return SpecToJobIconId.GetValueOrDefault(spec!);
    }
}
