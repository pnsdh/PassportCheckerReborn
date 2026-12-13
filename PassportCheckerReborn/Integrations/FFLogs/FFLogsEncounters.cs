using System;
using System.Collections.Generic;

namespace PassportCheckerReborn.Integrations.FFLogs;

/// <summary>
/// The FFLogs duty → encounter mapping (keyed by the game's ContentFinderCondition DutyId) and its lookups.
/// </summary>
internal static class FFLogsEncounters
{
    private const int DifficultyNormal = 100;
    internal const int DifficultySavage = 101;

    /// <summary>
    /// A single duty → FFLogs encounter mapping. Keyed by ContentFinderCondition <see cref="DutyId"/>
    /// (the game's DutyId), which is language-neutral and identical across regions — so this resolves on
    /// every client, including the Korean client whose Excel sheet has no English strings. Multi-phase
    /// fights set <see cref="SecondaryEncounterId"/> (e.g. M4 Savage P1/P2).
    /// </summary>
    /// <param name="HistoricalEncounterIds">
    /// FFLogs re-lists persistent duties (Ultimates) under a NEW encounter ID every expansion, so a
    /// character's kills scatter across several IDs. This holds the SAME fight's encounter IDs from
    /// <b>older</b> expansions (the current-expansion one is <see cref="PrimaryEncounterId"/>). When set,
    /// kills are summed across all of them and the best parse is taken across all of them, so a veteran
    /// who cleared in a previous expansion still shows as cleared. Only Ultimates need this; per-tier
    /// content (Savage/Extreme/Chaotic) is never re-listed, so leave it <c>null</c>.
    /// </param>
    /// <param name="TracksProgression">
    /// Whether FFLogs links wipe-only reports of this duty to the characters in them. It only does so for the
    /// current Savage tier and the current Ultimate; for everything else a report with no kill never shows up
    /// in <c>recentReports</c> (measured 2026-10: 0–1 of 2–39 wipe-only reports per zone linked, against all of
    /// them for zones 73 and 76), so a progression read costs ~9x a rankings read and almost never finds
    /// anything. Move this flag to the new content each tier.
    /// </param>
    internal readonly record struct DutyEntry(
        uint DutyId, string Name, int ZoneId, int PrimaryEncounterId, int? SecondaryEncounterId, int Difficulty,
        int[]? HistoricalEncounterIds = null, bool TracksProgression = false);

    /// <summary>
    /// Single source of truth for the FFLogs duty mapping — update this ONE list each content tier.
    /// <para>DutyId: the game's ContentFinderCondition RowId (read it from the "[PCR:Refresh] … DutyId="
    /// log line, or xivapi/ffxiv-datamining). ZoneId/EncounterId: from FFLogs. Name: shown in the manual
    /// duty dropdown and keeps the list readable.</para>
    /// </summary>
    private static readonly DutyEntry[] Duties =
    {
        // ── Savage — AAC Light-heavyweight ──
        new(986,  "AAC Light-heavyweight M1 (Savage)", 62, 93,  null, DifficultySavage),
        new(988,  "AAC Light-heavyweight M2 (Savage)", 62, 94,  null, DifficultySavage),
        new(990,  "AAC Light-heavyweight M3 (Savage)", 62, 95,  null, DifficultySavage),
        new(992,  "AAC Light-heavyweight M4 (Savage)", 62, 96,  null, DifficultySavage),

        // ── Savage — AAC Cruiserweight ──
        new(1020, "AAC Cruiserweight M1 (Savage)",     68, 97,  null, DifficultySavage),
        new(1022, "AAC Cruiserweight M2 (Savage)",     68, 98,  null, DifficultySavage),
        new(1024, "AAC Cruiserweight M3 (Savage)",     68, 99,  null, DifficultySavage),
        new(1026, "AAC Cruiserweight M4 (Savage)",     68, 100, null, DifficultySavage),

        // ── Savage — AAC Heavyweight (M4 is two phases) — current tier, so progression is read ──
        new(1069, "AAC Heavyweight M1 (Savage)",       73, 101, null, DifficultySavage, TracksProgression: true),
        new(1071, "AAC Heavyweight M2 (Savage)",       73, 102, null, DifficultySavage, TracksProgression: true),
        new(1073, "AAC Heavyweight M3 (Savage)",       73, 103, null, DifficultySavage, TracksProgression: true),
        new(1075, "AAC Heavyweight M4 (Savage)",       73, 104, 105,  DifficultySavage, TracksProgression: true),

        // ── Chaotic ──
        new(1010, "The Cloud of Darkness (Chaotic)",   66, 2061, null, DifficultyNormal),

        // ── Unreal (rotating — keep only the currently-active one) ──
        new(1118, "Shinryu's Domain (Unreal)",         64, 3013, null, DifficultyNormal),

        // ── Extreme ──
        new(833,  "Worqor Lar Dor (Extreme)",                58, 1071, null, DifficultyNormal),
        new(996,  "Everkeep (Extreme)",                      58, 1072, null, DifficultyNormal),
        new(1017, "The Minstrel's Ballad: Sphene's Burden",  58, 1078, null, DifficultyNormal),
        new(1031, "Recollection (Extreme)",                  67, 1080, null, DifficultyNormal),
        new(1062, "The Minstrel's Ballad: Necron's Embrace", 67, 1081, null, DifficultyNormal),
        new(1044, "The Windward Wilds (Extreme)",            67, 1082, null, DifficultyNormal),
        new(1077, "Hell on Rails (Extreme)",                 72, 1083, null, DifficultyNormal),
        new(1116, "The Unmaking (Extreme)",                  72, 1084, null, DifficultyNormal),

        // ── Ultimate ──
        // The last arg is HistoricalEncounterIds: the SAME fight's encounter IDs from OLDER expansions
        // (FFLogs re-lists each Ultimate under a fresh ID every expansion). Kills are summed and the best
        // parse is taken across [primary + historical], so a clear from any expansion counts. The primary
        // here is the current (Dawntrail) listing; historical are the prior-expansion listings in age order.
        //   Zone map: 19=Ultimates(Stormblood) 30=Ultimates(Shadowbringers) 43=Ultimates(Endwalker) 59=Ultimates(Dawntrail)
        // FRU (7.1) and Dancing Mad (7.5) were introduced IN Dawntrail, so they have no older listings.
        // Historical arrays are ordered newest→oldest expansion: [EW(43), ShB(30), SB(19)].
        new(280,  "The Unending Coil of Bahamut (Ultimate)", 59, 1073, null, DifficultyNormal, [1060, 1047, 1039]),
        new(539,  "The Weapon's Refrain (Ultimate)",         59, 1074, null, DifficultyNormal, [1061, 1048, 1042]),
        new(694,  "The Epic of Alexander (Ultimate)",        59, 1075, null, DifficultyNormal, [1062, 1050]),
        new(788,  "Dragonsong's Reprise (Ultimate)",         59, 1076, null, DifficultyNormal, [1065]),
        new(908,  "The Omega Protocol (Ultimate)",           59, 1077, null, DifficultyNormal, [1068]),
        new(1006, "Futures Rewritten (Ultimate)",            65, 1079, null, DifficultyNormal),
        new(1094, "Dancing Mad (Ultimate)",                  76, 1085, null, DifficultyNormal, TracksProgression: true),
    };

    private static readonly Dictionary<uint, DutyEntry> DutyById;
    private static readonly Dictionary<string, DutyEntry> DutyByName;
    private static readonly Dictionary<int, DutyEntry> DutyByEncounterId;

    static FFLogsEncounters()
    {
        DutyById = new Dictionary<uint, DutyEntry>();
        DutyByName = new Dictionary<string, DutyEntry>(StringComparer.OrdinalIgnoreCase);
        DutyByEncounterId = new Dictionary<int, DutyEntry>();
        foreach (var d in Duties)
        {
            DutyById[d.DutyId] = d;
            DutyByName[d.Name] = d;
            DutyByEncounterId[d.PrimaryEncounterId] = d;
            if (d.SecondaryEncounterId is { } secondary)
            {
                DutyByEncounterId[secondary] = d;
            }

            if (d.HistoricalEncounterIds is { } historical)
            {
                foreach (var h in historical)
                {
                    DutyByEncounterId[h] = d;
                }
            }
        }
    }

    public static bool TryGetDifficulty(int encounterId, out int difficulty)
    {
        var found = DutyByEncounterId.TryGetValue(encounterId, out var duty);
        difficulty = duty.Difficulty;
        return found;
    }

    /// <summary>
    /// Returns the FFLogs encounter IDs for the given FFXIV duty name (with a multi-phase secondary),
    /// or <c>null</c> if not mapped.
    /// </summary>
    public static (int PrimaryEncounterId, int? SecondaryEncounterId)? GetEncounterIdsForDuty(string? dutyName)
        => dutyName != null && DutyByName.TryGetValue(dutyName, out var d)
            ? (d.PrimaryEncounterId, d.SecondaryEncounterId)
            : null;

    /// <summary>
    /// Returns the FFLogs encounter IDs for the given ContentFinderCondition RowId (the game's DutyId),
    /// falling back to <paramref name="fallbackDutyName"/> when the id isn't mapped (e.g. a manual
    /// dropdown selection passes DutyId 0). RowId keying is language-neutral, so this works on KR.
    /// </summary>
    public static (int PrimaryEncounterId, int? SecondaryEncounterId)? GetEncounterIdsForDuty(
        uint dutyId,
        string? fallbackDutyName = null)
    {
        if (dutyId > 0 && DutyById.TryGetValue(dutyId, out var d))
        {
            return (d.PrimaryEncounterId, d.SecondaryEncounterId);
        }

        return GetEncounterIdsForDuty(fallbackDutyName);
    }

    /// <summary>
    /// Resolves the full <see cref="DutyEntry"/> for a duty id (falling back to the localized-name lookup),
    /// or <c>null</c> when the duty isn't mapped. Used to reach <see cref="DutyEntry.HistoricalEncounterIds"/>.
    /// </summary>
    internal static DutyEntry? GetDutyEntry(uint dutyId, string? fallbackDutyName)
    {
        if (dutyId > 0 && DutyById.TryGetValue(dutyId, out var byId))
        {
            return byId;
        }

        if (fallbackDutyName != null && DutyByName.TryGetValue(fallbackDutyName, out var byName))
        {
            return byName;
        }

        return null;
    }

    /// <summary>
    /// Returns every mapped duty as (DutyId, English name), for building the manual duty dropdown.
    /// The dropdown resolves each DutyId to a localised display name from the game, so the English
    /// name here is only the internal key.
    /// </summary>
    public static IReadOnlyList<(uint DutyId, string Name)> GetSupportedDuties()
    {
        var list = new List<(uint DutyId, string Name)>(Duties.Length);
        foreach (var d in Duties)
        {
            list.Add((d.DutyId, d.Name));
        }

        return list;
    }
}
