using System.Collections.Generic;

namespace PassportCheckerReborn.Integrations.FFLogs;

public record EncounterParseResult(
    bool HasData,
    bool IsEncounterSpecific,
    int TotalKills,
    double? BestParse,
    double? LowestBossHpPct,
    double? AverageParsePercent)
{
    public static readonly EncounterParseResult NoLogs = new(false, true, 0, null, null, null);
    public static readonly EncounterParseResult NotFound = NoLogs with { CharacterNotFound = true };
    public static readonly EncounterParseResult Failed = NoLogs with { LookupFailed = true };

    /// <summary>
    /// True when FFLogs has no character with this name on this server (never uploaded, or renamed /
    /// transferred since). Unlike <see cref="LookupFailed"/> this is a real answer, so it is cached.
    /// </summary>
    public bool CharacterNotFound { get; init; }

    /// <summary>
    /// True when the lookup request itself failed (network error, rate limit, bad response) rather than the
    /// player genuinely having no logs. Lets the UI show "lookup failed" instead of a misleading "No logs".
    /// Failure results are never cached, so the next refresh retries.
    /// </summary>
    public bool LookupFailed { get; init; }
    public bool Phase1LookupFailed { get; init; }
    public bool Phase2LookupFailed { get; init; }
    public double? Phase1BestParse { get; init; }
    public double? Phase2BestParse { get; init; }
    public double? Phase1LowestBossHpPct { get; init; }
    public double? Phase2LowestBossHpPct { get; init; }
    public int? Phase1TotalKills { get; init; }
    public int? Phase2TotalKills { get; init; }

    /// <summary>For a two-phase fight, the FULL single-encounter result of each phase (P1/P2), so the overlay
    /// can render each phase with its own kills and own parse/progression. Null on single-phase fights.</summary>
    public EncounterParseResult? Phase1Result { get; init; }
    public EncounterParseResult? Phase2Result { get; init; }

    /// <summary>
    /// True when the player has no clear and progression wasn't looked up because FFLogs doesn't record it for
    /// this duty (only the current Savage tier and Ultimate). "No logs" then means "no clear", not "never tried".
    /// </summary>
    public bool ProgressionNotTracked { get; init; }

    /// <summary>
    /// True when the character has made their FFLogs rankings private, so whether they cleared is unknown.
    /// A real answer, so it is cached.
    /// </summary>
    public bool RankingsHidden { get; init; }

    /// <summary>
    /// For a no-kill player, the phase (lastPhase) reached on their best progression pull, so the UI can
    /// show e.g. "P4 · 3%". Null for single-phase fights or when phase data is unavailable.
    /// </summary>
    public int? ProgLastPhase { get; init; }

    public double? CurrentJobBestParse { get; init; }

    /// <summary>
    /// Best parse per FFLogs spec. Cached results are keyed by player rather than job, so this lets the
    /// current-job parse be re-derived when the same player is seen on another job, without a new request.
    /// </summary>
    public IReadOnlyDictionary<string, double>? BestParseBySpec { get; init; }

    /// <summary>FFLogs spec name for the overall best parse (any job).</summary>
    public string? BestParseSpec { get; init; }

    public string? BestParseJobAbbreviation { get; init; }
    public uint? BestParseJobIconId { get; init; }
}
