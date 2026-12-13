using PassportCheckerReborn.Players;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Integrations.FFLogs;

public sealed class FFLogsService : IDisposable
{
    private const string ApiUrl = "https://www.fflogs.com/api/v2/client";
    private const int MaxConcurrentRequests = 3;

    // How many recent reports per player to scan for progression pulls. Larger = catches older prog at
    // the cost of more API points. FFLogs has no "furthest pull ever" field, so this is the practical window.
    private const int ProgressionReportLimit = 10;

    private static readonly TimeSpan ResultLifetime = TimeSpan.FromMinutes(10);

    private readonly ApiHttpClient http = new(MaxConcurrentRequests);
    private readonly FFLogsTokenProvider tokens;

    // Keyed by player and duty, not job: the current-job parse is re-derived from BestParseBySpec on a hit.
    private readonly ExpiringCache<(string Name, string World, int EncounterId), EncounterParseResult> encounterCache = new(ResultLifetime);
    private readonly ExpiringCache<(string Name, string World), EncounterParseResult> averageCache = new(ResultLifetime);

    // Fork: encounter lookups still running, by the same key as the cache, so a second overlay asking for the same
    // player at the same time waits for the first lookup instead of paying for its own.
    private readonly ConcurrentDictionary<(string Name, string World, int EncounterId), Task<EncounterParseResult>> inFlight = new();

    // Latest rate-limit counters, opportunistically captured from every query response (see QueryAsync),
    // so the usage meter reflects real spending without a dedicated request. Held as a single immutable
    // reference so the UI thread's read and the query threads' write are atomic (no torn struct reads).
    private sealed record RateLimitSnapshot(
        int LimitPerHour, double PointsSpentThisHour, int PointsResetInSeconds, DateTime AsOfUtc);

    private volatile RateLimitSnapshot? rateLimitSnapshot;

    public FFLogsService()
    {
        tokens = new FFLogsTokenProvider(http);
    }

    public void Dispose()
    {
        http.Dispose();
    }

    public Task<bool> TestCredentialsAsync(string clientId, string clientSecret)
    {
        return tokens.TestCredentialsAsync(clientId, clientSecret);
    }

    /// <summary>
    /// The most recent rate-limit counters piggybacked onto normal traffic (and when they were captured),
    /// or <c>null</c> if no query has carried them yet. Lets the usage display reflect real spending without
    /// spending a dedicated request.
    /// </summary>
    public (int LimitPerHour, double PointsSpentThisHour, int PointsResetInSeconds, DateTime AsOfUtc)? GetCachedRateLimit()
        => rateLimitSnapshot is { } rl
            ? (rl.LimitPerHour, rl.PointsSpentThisHour, rl.PointsResetInSeconds, rl.AsOfUtc)
            : null;

    /// <summary>
    /// Fetches the current API rate-limit usage: points spent this hour, the hourly limit, and
    /// seconds until the counter resets. Returns <c>null</c> if the query fails (e.g. bad credentials).
    /// </summary>
    public async Task<(int LimitPerHour, double PointsSpentThisHour, int PointsResetInSeconds)?> GetRateLimitAsync()
    {
        using var doc = await QueryAsync("{ rateLimitData { limitPerHour pointsSpentThisHour pointsResetIn } }");
        return doc is not null && ReadRateLimit(doc.RootElement) is { } rl
            ? (rl.LimitPerHour, rl.PointsSpentThisHour, rl.PointsResetInSeconds)
            : null;
    }

    /// <summary>
    /// Batched zone-average lookup for an unmapped duty: one request fetches every member's overall best
    /// performance average.
    /// </summary>
    public async Task<Dictionary<int, EncounterParseResult>> GetOverallParsesAsync(IReadOnlyList<PartyMemberInfo> members)
    {
        var indices = new int[members.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = i;
        }

        var averages = await GetZoneAveragesAsync(members, indices);
        var results = new Dictionary<int, EncounterParseResult>();
        for (var i = 0; i < members.Count; i++)
        {
            results[i] = averages.GetValueOrDefault(i, EncounterParseResult.NoLogs);
        }

        return results;
    }

    /// <summary>
    /// Fetches parse/kill data for all members for a whole DUTY (identified by its ContentFinderCondition
    /// RowId, falling back to <paramref name="fallbackDutyName"/>). Transparently handles multi-phase fights
    /// (P1/P2) and Ultimates that FFLogs re-lists per expansion: for a duty with
    /// <see cref="FFLogsEncounters.DutyEntry.HistoricalEncounterIds"/>, kills are summed and the best parse is taken across
    /// every expansion's listing, so a clear from any expansion still counts.
    /// Returns an empty dictionary when the duty isn't mapped (caller should fall back to a zone average).
    /// <para><paramref name="onMemberUpdated"/>, if supplied, is invoked (member index, result) as each
    /// member's data becomes ready — the fast kill/parse data fires first, then the slower progression fills
    /// in — so the UI can render progressively instead of waiting for the whole batch. It may be called from a
    /// background thread and more than once per member.</para>
    /// </summary>
    public async Task<Dictionary<int, EncounterParseResult>> GetEncounterDataAsync(
        IReadOnlyList<PartyMemberInfo> members,
        uint dutyId,
        string? fallbackDutyName,
        Action<int, EncounterParseResult>? onMemberUpdated = null)
    {
        var results = new Dictionary<int, EncounterParseResult>();
        if (FFLogsEncounters.GetDutyEntry(dutyId, fallbackDutyName) is not { } entry)
        {
            return results;
        }

        // Serve cache hits directly; only the misses (with a resolvable name) hit the API.
        var pending = new List<int>();
        var waiting = new List<(int Index, Task<EncounterParseResult> Lookup)>();
        var owned = new Dictionary<int, TaskCompletionSource<EncounterParseResult>>();
        for (var i = 0; i < members.Count; i++)
        {
            if (string.IsNullOrEmpty(members[i].Name))
            {
                continue;
            }

            var key = EncounterKey(members[i], entry);
            if (encounterCache.TryGet(key, out var cached))
            {
                // The cache is keyed by player, not job, so the current-job parse is re-derived for the job
                // the member is on now (no extra request).
                cached = WithCurrentJob(cached, members[i].JobAbbreviation);
                results[i] = cached;
                onMemberUpdated?.Invoke(i, cached);
                continue;
            }

            // Fork: a player another lookup (the other overlay) is already fetching is waited for, not fetched
            // again, so the same API points aren't spent twice.
            var lookup = new TaskCompletionSource<EncounterParseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (inFlight.TryAdd(key, lookup.Task))
            {
                owned[i] = lookup;
                pending.Add(i);
            }
            else if (inFlight.TryGetValue(key, out var running))
            {
                waiting.Add((i, running));
            }
            else
            {
                pending.Add(i);
            }
        }

        try
        {
            if (pending.Count > 0)
            {
                foreach (var (i, result) in await ComputeDutyDataAsync(members, pending, entry, onMemberUpdated))
                {
                    results[i] = result;

                    // Never cache a failed lookup — leave it out so the next refresh retries.
                    if (!result.LookupFailed)
                    {
                        encounterCache.Set(EncounterKey(members[i], entry), result);
                    }
                }
            }
        }
        finally
        {
            // Hand this lookup's results to anyone waiting on them (a failure if it never produced one).
            foreach (var (i, lookup) in owned)
            {
                lookup.TrySetResult(results.TryGetValue(i, out var result) ? result : EncounterParseResult.Failed);
                inFlight.TryRemove(KeyValuePair.Create(EncounterKey(members[i], entry), lookup.Task));
            }
        }

        foreach (var (i, lookup) in waiting)
        {
            var result = WithCurrentJob(await lookup, members[i].JobAbbreviation);
            results[i] = result;
            onMemberUpdated?.Invoke(i, result);
        }

        return results;
    }

    private async Task<JsonDocument?> QueryAsync(string graphqlQuery)
    {
        try
        {
            // Piggyback the (cheap) rate-limit counters onto every query so the usage meter stays current
            // from ordinary traffic — no dedicated request needed. Skip if the query already asks for them.
            var query = graphqlQuery.Contains("rateLimitData", StringComparison.Ordinal)
                ? graphqlQuery
                : InjectRateLimitField(graphqlQuery);

            var body = JsonSerializer.Serialize(new { query });
            using var response = await SendQueryAsync(body);
            if (response is null)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                Plugin.Log.Warning($"[FFLogsService] GraphQL request failed: {(int)response.StatusCode}");
                return null;
            }

            var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            if (ReadRateLimit(doc.RootElement) is { } rateLimit)
            {
                rateLimitSnapshot = rateLimit;
            }

            var hasErrors = doc.RootElement.TryGetPath(out var errors, "errors");
            if (doc.RootElement.TryGetPath(out _, "data"))
            {
                if (hasErrors)
                {
                    Plugin.Log.Debug($"[FFLogsService] GraphQL errors: {errors.GetRawText()}");
                }

                return doc;
            }

            Plugin.Log.Warning($"[FFLogsService] GraphQL query returned no data: {(hasErrors ? errors.GetRawText() : "no errors given")}");
            doc.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Timed out, or the plugin is unloading: the lookup just fails (not cached), no stack trace needed.
            Plugin.Log.Debug($"[FFLogsService] GraphQL request cancelled: {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[FFLogsService] Exception during GraphQL request.");
            return null;
        }
    }

    private async Task<HttpResponseMessage?> SendQueryAsync(string body)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await tokens.GetTokenAsync();
            if (token is null)
            {
                return null;
            }

            var response = await http.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, ApiUrl)
            {
                Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });

            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                return response;
            }

            tokens.Invalidate(token);
            if (attempt == 1)
            {
                return response;
            }

            response.Dispose();
        }

        return null;
    }

    /// <summary>Inserts the rateLimitData root field into a <c>{ … }</c> query so its counters ride along.</summary>
    private static string InjectRateLimitField(string query)
    {
        var brace = query.IndexOf('{');
        return brace < 0
            ? query
            : query.Insert(brace + 1, " rateLimitData { limitPerHour pointsSpentThisHour pointsResetIn }");
    }

    private static RateLimitSnapshot? ReadRateLimit(JsonElement root)
    {
        if (!root.TryGetPath(out var rateLimit, "data", "rateLimitData") || rateLimit.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new RateLimitSnapshot(
            (int)(rateLimit.GetNumberOrNull("limitPerHour") ?? 0),
            rateLimit.GetNumberOrNull("pointsSpentThisHour") ?? 0,
            (int)(rateLimit.GetNumberOrNull("pointsResetIn") ?? 0),
            DateTime.UtcNow);
    }

    /// <summary>
    /// Batched <c>zoneRankings</c> lookup for the given member indices in a single request: each member's best
    /// (or median) performance average, <see cref="EncounterParseResult.NotFound"/> for a character FFLogs
    /// doesn't have, and <see cref="EncounterParseResult.Failed"/> (not cached) for a request failure or a
    /// transient error. Answers are cached per character, so cached members don't hit the API.
    /// </summary>
    private async Task<Dictionary<int, EncounterParseResult>> GetZoneAveragesAsync(IReadOnlyList<PartyMemberInfo> members, IEnumerable<int> indices)
    {
        var results = new Dictionary<int, EncounterParseResult>();
        var pending = new List<int>();
        foreach (var i in indices)
        {
            if (averageCache.TryGet((members[i].Name, members[i].World), out var cached))
            {
                results[i] = cached;
            }
            else
            {
                pending.Add(i);
            }
        }

        var selectors = FFLogsQuery.BuildCharacterSelectors(members, pending);
        if (selectors.Count == 0)
        {
            return results;
        }

        foreach (var i in selectors.Keys)
        {
            results[i] = EncounterParseResult.Failed;
        }

        try
        {
            using var doc = await QueryAsync(FFLogsQuery.BuildCharacterQuery(selectors, "zoneRankings"));
            if (doc is null || !doc.RootElement.TryGetPath(out var characters, "data", "characterData"))
            {
                return results;
            }

            // A member whose alias failed transiently (timeout, rate limit, server error) stays failed, so it
            // isn't cached as "no average" for the whole cache window.
            var transientErrored = GetTransientlyErroredAliases(doc.RootElement);
            var anyErrored = GetErroredAliases(doc.RootElement);

            foreach (var i in selectors.Keys)
            {
                if (transientErrored.Contains(i))
                {
                    continue;
                }

                EncounterParseResult standing;
                if (!characters.TryGetPath(out var character, $"p{i}"))
                {
                    // A plain null with no error is FFLogs' answer for a name/server it has no character for.
                    standing = anyErrored.Contains(i) ? EncounterParseResult.NoLogs : EncounterParseResult.NotFound;
                }
                else
                {
                    double? average = null;
                    if (character.TryGetPath(out var rankings, "zoneRankings") && rankings.ValueKind == JsonValueKind.Object)
                    {
                        average = rankings.GetNumberOrNull("bestPerformanceAverage") ?? rankings.GetNumberOrNull("medianPerformanceAverage");
                    }

                    standing = new EncounterParseResult(average.HasValue, false, 0, average, null, null);
                }

                results[i] = standing;
                averageCache.Set((members[i].Name, members[i].World), standing);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[FFLogsService] Failed to parse zone rankings response.");
        }

        return results;
    }

    private static (string, string, int) EncounterKey(PartyMemberInfo member, FFLogsEncounters.DutyEntry entry)
    {
        return (member.Name, member.World, entry.PrimaryEncounterId);
    }

    /// <summary>
    /// Does the real API work for the cache-miss members at <paramref name="indices"/>, in at most two requests
    /// whatever the duty:
    /// <list type="number">
    /// <item>One rankings request covering every member and every listing of the fight: the fight itself, or
    /// P1 + P2 for a two-phase fight, plus for Ultimates the same fight's older-expansion listings (folded in).
    /// Characters FFLogs doesn't know come back as <see cref="EncounterParseResult.CharacterNotFound"/>.</item>
    /// <item>One progression request for the members without a clear, each reading their recent reports
    /// once for every phase they haven't cleared — only for duties that <see cref="FFLogsEncounters.DutyEntry.TracksProgression"/>.</item>
    /// </list>
    /// Clears/parses are published as soon as the rankings arrive; the rest once progression resolves.
    /// </summary>
    private async Task<Dictionary<int, EncounterParseResult>> ComputeDutyDataAsync(
        IReadOnlyList<PartyMemberInfo> members,
        List<int> indices,
        FFLogsEncounters.DutyEntry entry,
        Action<int, EncounterParseResult>? onUpdated)
    {
        var results = new Dictionary<int, EncounterParseResult>();

        void Publish(int i, EncounterParseResult r)
        {
            results[i] = r;
            onUpdated?.Invoke(i, r);
        }

        int[] phaseIds = entry.SecondaryEncounterId is { } secondary
            ? [entry.PrimaryEncounterId, secondary]
            : [entry.PrimaryEncounterId];
        var historical = entry.HistoricalEncounterIds ?? [];

        var batch = await QueryEncounterRankingsBatchAsync(members, indices, [.. phaseIds, .. historical]);
        if (batch is null)
        {
            // The request itself failed: everyone is retryable, nothing is cached.
            foreach (var i in indices)
            {
                Publish(i, EncounterParseResult.Failed);
            }

            return results;
        }

        // Each member's per-phase results, and the phases still needing progression (no clear).
        var phaseResults = new Dictionary<int, EncounterParseResult[]>();
        var needsProgression = new Dictionary<int, List<int>>();

        foreach (var i in indices)
        {
            if (batch.Failed.Contains(i))
            {
                Publish(i, EncounterParseResult.Failed);
                continue;
            }

            if (batch.NotFound.Contains(i))
            {
                // Known answer (cached): FFLogs has no such character, so there is no progression to look for.
                Publish(i, EncounterParseResult.NotFound);
                continue;
            }

            if (batch.Hidden.Contains(i))
            {
                // Known answer (cached): whether they cleared can't be told, and wipes read from their reports
                // would pass a clear off as progression, so no progression read either.
                Publish(i, EncounterParseResult.NoLogs with { RankingsHidden = true });
                continue;
            }

            if (!batch.Queried.Contains(i))
            {
                // The world couldn't be mapped to an FFLogs server.
                Publish(i, EncounterParseResult.NoLogs);
                continue;
            }

            batch.Data.TryGetValue(i, out var perEncounter);
            var phases = new EncounterParseResult[phaseIds.Length];
            for (var p = 0; p < phaseIds.Length; p++)
            {
                phases[p] = perEncounter != null && perEncounter.TryGetValue(phaseIds[p], out var d)
                    ? BuildSinglePhaseResult(d)
                    : EncounterParseResult.NoLogs;
            }

            // Ultimates (single-phase): a clear or parse from any expansion's listing counts.
            if (perEncounter != null)
            {
                foreach (var histId in historical)
                {
                    if (perEncounter.TryGetValue(histId, out var hist))
                    {
                        phases[0] = MergeHistorical(phases[0], hist);
                    }
                }
            }

            phaseResults[i] = phases;

            // FFLogs doesn't link this duty's wipe-only reports to characters (see TracksProgression), so there
            // is no progression to find: publish what the rankings showed, marked so the UI can say why.
            if (!entry.TracksProgression)
            {
                var combined = CombinePhases(phases);
                Publish(i, combined.TotalKills > 0 ? combined : combined with { ProgressionNotTracked = true });
                continue;
            }

            // Progression is measured on the live listing of each phase without a clear (in any expansion).
            var uncleared = new List<int>();
            for (var p = 0; p < phaseIds.Length; p++)
            {
                if (phases[p].TotalKills == 0)
                {
                    uncleared.Add(phaseIds[p]);
                }
            }

            if (uncleared.Count > 0)
            {
                needsProgression[i] = uncleared;
            }
            else
            {
                Publish(i, CombinePhases(phases));
            }
        }

        if (needsProgression.Count > 0)
        {
            var (progression, progressionFailed) = await FetchProgressionDataAsync(members, needsProgression);
            foreach (var (i, encounters) in needsProgression)
            {
                var phases = phaseResults[i];
                if (progressionFailed.Contains(i))
                {
                    // Keep what the rankings already showed (e.g. a two-phase fight's P1 clear); the phases
                    // whose progression couldn't be read show as failed, and the whole result is retried.
                    for (var p = 0; p < phaseIds.Length; p++)
                    {
                        if (encounters.Contains(phaseIds[p]))
                        {
                            phases[p] = EncounterParseResult.Failed;
                        }
                    }

                    Publish(i, CombinePhases(phases) with { LookupFailed = true });
                    continue;
                }

                var incomplete = false;
                for (var p = 0; p < phaseIds.Length; p++)
                {
                    if (encounters.Contains(phaseIds[p]) && progression.TryGetValue((i, phaseIds[p]), out var prog))
                    {
                        phases[p] = prog;
                        incomplete |= prog.LookupFailed;
                    }
                }

                // A best pull read from incomplete data is shown, but left out of the cache so it's read again.
                var combined = CombinePhases(phases);
                Publish(i, incomplete ? combined with { LookupFailed = true } : combined);
            }
        }

        // No zone-average fallback for mapped duties on purpose: for a specific encounter we only want that
        // encounter's data — a current-tier average was more confusing than helpful, and skipping it also
        // avoids spending points on it. (The unmapped-duty path still shows a zone average as its only signal.)
        return results;
    }

    /// <summary>
    /// A single fight's result as is, or a two-phase fight's P1 and P2 results combined: full clears are the
    /// smaller kill count, parse and best-parse job come from the most relevant phase (P2, else P1), and each
    /// phase's own result is kept so the overlay can show both.
    /// </summary>
    private static EncounterParseResult CombinePhases(EncounterParseResult[] phases)
    {
        if (phases.Length == 1)
        {
            return phases[0];
        }

        var phase1 = phases[0];
        var phase2 = phases[1];
        var best = phase2 is { HasData: true, TotalKills: > 0 } ? phase2
            : phase1 is { HasData: true, TotalKills: > 0 } ? phase1
            : phase2;

        var fullClears = Math.Min(phase1.TotalKills, phase2.TotalKills);
        return new EncounterParseResult(phase1.HasData || phase2.HasData, true, fullClears, best.BestParse, null, null)
        {
            Phase1BestParse = phase1.BestParse,
            Phase2BestParse = phase2.BestParse,
            Phase1LowestBossHpPct = phase1.LowestBossHpPct,
            Phase2LowestBossHpPct = phase2.LowestBossHpPct,
            Phase1TotalKills = phase1.TotalKills,
            Phase2TotalKills = phase2.TotalKills,
            Phase1LookupFailed = phase1.LookupFailed,
            Phase2LookupFailed = phase2.LookupFailed,
            CurrentJobBestParse = MaxNullable(phase1.CurrentJobBestParse, phase2.CurrentJobBestParse),
            BestParseBySpec = MergeSpecBests(phase1.BestParseBySpec, phase2.BestParseBySpec),
            BestParseSpec = best.BestParseSpec,
            BestParseJobAbbreviation = best.BestParseJobAbbreviation,
            BestParseJobIconId = best.BestParseJobIconId,
            // Full per-phase results so the overlay can render P1 and P2 each as its own single-phase cell.
            Phase1Result = phase1,
            Phase2Result = phase2,
        };
    }

    /// <summary>
    /// What one rankings batch returned: memberIndex → (encounterId → rank data), which members were actually
    /// queried (their world maps to an FFLogs server), which ones FFLogs has no character for, which ones have
    /// hidden their rankings, and which ones hit a transient per-member error (retryable).
    /// </summary>
    private sealed record RankingsBatch(
        Dictionary<int, Dictionary<int, EncounterRankData>> Data,
        HashSet<int> Queried,
        HashSet<int> NotFound,
        HashSet<int> Hidden,
        HashSet<int> Failed);

    /// <summary>
    /// One-request batch of encounterRankings for every (member × encounter) pair via GraphQL aliases, so a
    /// single HTTP round-trip covers all members and all encounter IDs. Returns <c>null</c> when the request
    /// itself failed (so callers can distinguish a failure from "everyone has no data"). Progression is NOT
    /// fetched here.
    /// </summary>
    private async Task<RankingsBatch?> QueryEncounterRankingsBatchAsync(
        IReadOnlyList<PartyMemberInfo> members,
        IEnumerable<int> indices,
        IReadOnlyList<int> encounterIds)
    {
        var batch = new RankingsBatch([], [], [], [], []);
        var selectors = FFLogsQuery.BuildCharacterSelectors(members, indices);
        if (encounterIds.Count == 0 || selectors.Count == 0)
        {
            return batch;
        }

        batch.Queried.UnionWith(selectors.Keys);

        var fields = new StringBuilder();
        foreach (var encounterId in encounterIds)
        {
            if (fields.Length > 0)
            {
                fields.Append(' ');
            }

            fields.Append($"e{encounterId}: encounterRankings({FFLogsQuery.EncounterArguments(encounterId)})");
        }

        using var doc = await QueryAsync(FFLogsQuery.BuildCharacterQuery(selectors, fields.ToString()));
        if (doc is null || !doc.RootElement.TryGetPath(out var characters, "data", "characterData"))
        {
            return null;
        }

        try
        {
            var transientErrored = GetTransientlyErroredAliases(doc.RootElement);
            var anyErrored = GetErroredAliases(doc.RootElement);

            foreach (var i in batch.Queried)
            {
                if (transientErrored.Contains(i))
                {
                    batch.Failed.Add(i);
                    continue;
                }

                if (!characters.TryGetPath(out var character, $"p{i}"))
                {
                    // FFLogs answers a name/server it has no character for with a plain null and no error entry.
                    // A null that comes with an error is something else: treat it as plain "no data".
                    if (!anyErrored.Contains(i))
                    {
                        batch.NotFound.Add(i);
                    }

                    continue;
                }

                var currentJobSpec = Jobs.GetFFLogsSpec(members[i].JobAbbreviation);
                var perEncounter = new Dictionary<int, EncounterRankData>();
                var hidden = false;
                foreach (var encounterId in encounterIds)
                {
                    if (character.TryGetPath(out var rankings, $"e{encounterId}"))
                    {
                        if (IsRankingsHidden(rankings))
                        {
                            hidden = true;
                            break;
                        }

                        perEncounter[encounterId] = ParseEncounterRank(rankings, currentJobSpec);
                    }
                }

                if (hidden)
                {
                    batch.Hidden.Add(i);
                    continue;
                }

                if (perEncounter.Count > 0)
                {
                    batch.Data[i] = perEncounter;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[FFLogsService] Failed to parse encounter rankings response.");

            // Whoever wasn't read yet can't be told apart from "no data": retry them.
            foreach (var i in batch.Queried)
            {
                if (!batch.Data.ContainsKey(i) && !batch.NotFound.Contains(i))
                {
                    batch.Failed.Add(i);
                }
            }
        }

        return batch;
    }

    /// <summary>
    /// Whether an encounterRankings blob is FFLogs' refusal for a character whose rankings are private. It
    /// comes inside the JSON scalar as <c>{"error": "You do not have permission to see this character's
    /// rankings."}</c>, not as a GraphQL error, so it would otherwise parse as zero kills.
    /// </summary>
    private static bool IsRankingsHidden(JsonElement rankings)
    {
        return rankings.GetStringOrNull("error") is { } message
            && message.Contains("permission", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Extracts kills + best/current-job parse from one encounterRankings JSON blob.</summary>
    private static EncounterRankData ParseEncounterRank(JsonElement rankings, string? currentJobSpec)
    {
        var totalKills = (int)(rankings.GetNumberOrNull("totalKills") ?? 0);

        double? bestParse = null;
        string? bestSpec = null;
        double? currentJobBest = null;
        var bestBySpec = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (rankings.TryGetPath(out var ranks, "ranks") && ranks.ValueKind == JsonValueKind.Array)
        {
            foreach (var rank in ranks.EnumerateArray())
            {
                if (rank.GetNumberOrNull("rankPercent") is not { } percent)
                {
                    continue;
                }

                var spec = rank.GetStringOrNull("spec");
                RecordSpecBest(bestBySpec, spec, percent);

                if (bestParse is null || percent > bestParse)
                {
                    bestParse = percent;
                    bestSpec = spec;
                }

                if (currentJobSpec != null
                    && string.Equals(spec, currentJobSpec, StringComparison.OrdinalIgnoreCase)
                    && (currentJobBest is null || percent > currentJobBest))
                {
                    currentJobBest = percent;
                }
            }
        }

        return new EncounterRankData(totalKills, bestParse, bestSpec, currentJobBest, bestBySpec);
    }

    /// <summary>Keeps the highest parse seen per FFLogs spec.</summary>
    private static void RecordSpecBest(Dictionary<string, double> bestBySpec, string? spec, double pct)
    {
        if (spec != null && (!bestBySpec.TryGetValue(spec, out var prev) || pct > prev))
        {
            bestBySpec[spec] = pct;
        }
    }

    /// <summary>Per-spec bests of two results combined, keeping the higher parse for each spec.</summary>
    private static IReadOnlyDictionary<string, double>? MergeSpecBests(
        IReadOnlyDictionary<string, double>? a, IReadOnlyDictionary<string, double>? b)
    {
        if (a is null || b is null)
        {
            return a ?? b;
        }

        var merged = new Dictionary<string, double>(a, StringComparer.OrdinalIgnoreCase);
        foreach (var (spec, pct) in b)
        {
            RecordSpecBest(merged, spec, pct);
        }

        return merged;
    }

    /// <summary>
    /// <paramref name="result"/> with its current-job parse taken for <paramref name="jobAbbreviation"/>, from
    /// the per-spec bests it carries. Results without per-spec data are returned unchanged.
    /// </summary>
    private static EncounterParseResult WithCurrentJob(EncounterParseResult result, string jobAbbreviation)
    {
        if (result.BestParseBySpec is not { } bySpec)
        {
            return result;
        }

        var spec = Jobs.GetFFLogsSpec(jobAbbreviation);
        return result with
        {
            CurrentJobBestParse = spec != null && bySpec.TryGetValue(spec, out var pct) ? pct : null,
        };
    }

    /// <summary>Builds a single-phase <see cref="EncounterParseResult"/> from one encounter's raw rank data.</summary>
    private static EncounterParseResult BuildSinglePhaseResult(EncounterRankData d)
        => new(d.TotalKills > 0, true, d.TotalKills, d.BestParse, null, null)
        {
            CurrentJobBestParse = d.CurrentJobBestParse,
            BestParseBySpec = d.BestParseBySpec,
            BestParseSpec = d.BestParseSpec,
            BestParseJobAbbreviation = Jobs.FromFFLogsSpec(d.BestParseSpec),
            BestParseJobIconId = Jobs.GetIconIdForFFLogsSpec(d.BestParseSpec),
        };

    /// <summary>
    /// Folds an older-expansion listing's rank data into the current result: kills summed, best/current-job
    /// parse taken as the max across expansions, best-parse job following whichever expansion parsed higher.
    /// </summary>
    private static EncounterParseResult MergeHistorical(EncounterParseResult current, EncounterRankData hist)
    {
        var combinedKills = current.TotalKills + hist.TotalKills;
        var histParseWins = (hist.BestParse ?? double.NegativeInfinity) > (current.BestParse ?? double.NegativeInfinity);

        return current with
        {
            HasData = current.HasData || hist.TotalKills > 0 || combinedKills > 0,
            TotalKills = combinedKills,
            BestParse = MaxNullable(current.BestParse, hist.BestParse),
            CurrentJobBestParse = MaxNullable(current.CurrentJobBestParse, hist.CurrentJobBestParse),
            BestParseBySpec = MergeSpecBests(current.BestParseBySpec, hist.BestParseBySpec),
            BestParseSpec = histParseWins ? hist.BestParseSpec : current.BestParseSpec,
            BestParseJobAbbreviation = histParseWins ? Jobs.FromFFLogsSpec(hist.BestParseSpec) : current.BestParseJobAbbreviation,
            BestParseJobIconId = histParseWins ? Jobs.GetIconIdForFFLogsSpec(hist.BestParseSpec) : current.BestParseJobIconId,
        };
    }

    private static double? MaxNullable(double? a, double? b)
        => a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : a ?? b;

    /// <summary>Kills + parse extracted from a single encounterRankings blob (one member, one encounter).</summary>
    private readonly record struct EncounterRankData(
        int TotalKills, double? BestParse, string? BestParseSpec, double? CurrentJobBestParse,
        IReadOnlyDictionary<string, double>? BestParseBySpec);

    /// <summary>
    /// Fetches progression for no-clear members in ONE nested request: each member's recent reports are read
    /// once, with one aliased <c>fights</c> list per encounter they haven't cleared (both phases of a two-phase
    /// fight in the same read). The best pull per encounter is the wipe with the lowest <c>fightPercentage</c>
    /// (phase-aware, lower = closer to a kill); its <c>bossPercentage</c> and <c>lastPhase</c> drive a
    /// "P4 · 3%" display. Returns (member, encounter) → result for every requested pair it could answer, and
    /// the members whose progression couldn't be read (request failure or transient error; retryable).
    /// </summary>
    private async Task<(Dictionary<(int Member, int Encounter), EncounterParseResult> Results, HashSet<int> Failed)>
        FetchProgressionDataAsync(IReadOnlyList<PartyMemberInfo> members, Dictionary<int, List<int>> encountersByMember)
    {
        var results = new Dictionary<(int Member, int Encounter), EncounterParseResult>();
        var failed = new HashSet<int>();
        var selectors = FFLogsQuery.BuildCharacterSelectors(members, encountersByMember.Keys);
        if (selectors.Count == 0)
        {
            return (results, failed);
        }

        // masterData.actors + fights.friendlyPlayers let us keep ONLY the fights this character actually
        // took part in. recentReports.fights otherwise returns EVERY fight of the encounter in each
        // report, including other players' pulls in large shared/community logs — which would surface a
        // stranger's wipes as this player's progression.
        var query = FFLogsQuery.BuildCharacterQuery(selectors, i =>
            $@"recentReports(limit: {ProgressionReportLimit}) {{ data {{ masterData {{ actors(type: ""Player"") {{ id name server }} }} {ProgressionFightFields(encountersByMember[i])} }} }}");

        using var doc = await QueryAsync(query);
        if (doc is null)
        {
            // Couldn't tell: retry rather than cache a wrong "No logs".
            Plugin.Log.Warning("[FFLogsService] Progression query failed; members will be retried.");
            failed.UnionWith(selectors.Keys);
            return (results, failed);
        }

        var answered = new HashSet<int>();
        try
        {
            failed.UnionWith(GetTransientlyErroredAliases(doc.RootElement));

            if (doc.RootElement.TryGetPath(out var characters, "data", "characterData"))
            {
                foreach (var i in selectors.Keys)
                {
                    if (failed.Contains(i))
                    {
                        continue;
                    }

                    // Each member on its own: an unexpected shape for one (left unanswered, so retried) mustn't
                    // cost the others their results.
                    try
                    {
                        if (characters.TryGetPath(out var reports, $"p{i}", "recentReports", "data")
                            && reports.ValueKind == JsonValueKind.Array)
                        {
                            var memberName = members[i].Name;
                            var memberServer = FFLogsQuery.GetFFLogsServer(members[i].World)?.Slug;
                            var unreadable = false;
                            foreach (var encounterId in encountersByMember[i])
                            {
                                var (best, incomplete) = BestProgressionPull(reports, memberName, memberServer, $"f{encounterId}");
                                if (best != null)
                                {
                                    // Some reports couldn't be attributed: the best pull found is only the best KNOWN
                                    // one, so it's marked failed (shown, not cached) and read again next time.
                                    results[(i, encounterId)] = incomplete ? best with { LookupFailed = true } : best;
                                }
                                else if (incomplete)
                                {
                                    // Nothing usable, but pulls were there that couldn't be read: retry rather than
                                    // cache "no progression" (as upstream, bc7bb6e).
                                    unreadable = true;
                                }
                            }

                            if (unreadable)
                            {
                                continue;
                            }
                        }

                        answered.Add(i);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.Warning(ex, $"[FFLogsService] Failed to parse progression for member {i}.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[FFLogsService] Failed to parse progression response.");
        }

        // A member we never got to read (bad response, parse failure) is retryable; one we read but found no
        // wipes for simply has no progression on that encounter.
        foreach (var i in selectors.Keys)
        {
            if (!answered.Contains(i))
            {
                failed.Add(i);
                continue;
            }

            foreach (var encounterId in encountersByMember[i])
            {
                results.TryAdd((i, encounterId), EncounterParseResult.NoLogs);
            }
        }

        return (results, failed);
    }

    /// <summary>One aliased wipe-only <c>fights</c> list per encounter, for a member's progression read.</summary>
    private static string ProgressionFightFields(List<int> encounterIds)
    {
        var fields = new StringBuilder();
        foreach (var encounterId in encounterIds)
        {
            // Savage raids share ONE encounter ID across Normal + Savage difficulties, so filter to Savage to keep
            // a first-timer's Normal (Story-mode) pulls of that boss out. Single-difficulty content (Ultimate /
            // Extreme / Unreal / Chaotic) has no such overlap, so it needs no filter.
            var difficulty = FFLogsEncounters.TryGetDifficulty(encounterId, out var d) && d == FFLogsEncounters.DifficultySavage
                ? $", difficulty: {FFLogsEncounters.DifficultySavage}"
                : string.Empty;

            // killType: Wipes leaves kills out server-side; progression only reads wipes.
            fields.Append($"f{encounterId}: fights(encounterID: {encounterId}{difficulty}, killType: Wipes) {{ kill fightPercentage bossPercentage lastPhase friendlyPlayers }} ");
        }

        return fields.ToString();
    }

    /// <summary>
    /// The best no-kill pull on one encounter across a character's recent reports: the lowest-fightPercentage
    /// wipe this character took part in, read from each report's aliased <paramref name="fightsAlias"/> list.
    /// Null when there is none. <c>Incomplete</c> is set when a report had pulls of the fight that couldn't be
    /// attributed because its participant data (masterData actors, or a fight's friendlyPlayers) didn't come back.
    /// </summary>
    private static (EncounterParseResult? Best, bool Incomplete) BestProgressionPull(
        JsonElement reports, string memberName, string? memberServer, string fightsAlias)
    {
        double? bestFightPct = null;
        double? bestBossPct = null;
        int? bestPhase = null;
        var incomplete = false;

        foreach (var report in reports.EnumerateArray())
        {
            if (!report.TryGetPath(out var fights, fightsAlias) || fights.ValueKind != JsonValueKind.Array
                || fights.GetArrayLength() == 0)
            {
                continue;
            }

            if (!report.TryGetPath(out var actors, "masterData", "actors") || actors.ValueKind != JsonValueKind.Array)
            {
                incomplete = true;
                continue;
            }

            // Actor ids for this character in this report (matched by name and server). recentReports is scoped
            // to this character, so they are present; used to drop other players' fights.
            var myActorIds = CollectActorIds(report, memberName, memberServer);

            foreach (var fight in fights.EnumerateArray())
            {
                if (!fight.TryGetPath(out var friendly, "friendlyPlayers") || friendly.ValueKind != JsonValueKind.Array)
                {
                    incomplete = true;
                    continue;
                }

                // Skip kills – we only want wipe data for progression. Only count pulls this character actually
                // participated in (see the query comment).
                if ((fight.TryGetPath(out var kill, "kill") && kill.ValueKind == JsonValueKind.True)
                    || !FightIncludesActor(fight, myActorIds)
                    || fight.GetNumberOrNull("fightPercentage") is not { } fightPct
                    || fightPct >= bestFightPct)
                {
                    continue;
                }

                bestFightPct = fightPct;
                bestBossPct = fight.GetNumberOrNull("bossPercentage");
                bestPhase = (int?)fight.GetNumberOrNull("lastPhase");
            }
        }

        if (!bestFightPct.HasValue)
        {
            return (null, incomplete);
        }

        // Display value: boss HP % in the last phase reached, falling back to the fight %.
        return (new EncounterParseResult(true, true, 0, null, bestBossPct ?? bestFightPct.Value, null)
        {
            ProgLastPhase = bestPhase,
        }, incomplete);
    }

    /// <summary>
    /// Actor ids in <paramref name="report"/> whose player name equals <paramref name="name"/>. Used to keep
    /// only the character's own fights, since a report can contain many other players' pulls (large shared or
    /// community logs). <c>recentReports</c> is scoped to this character, so a match is expected to exist.
    /// </summary>
    private static HashSet<int> CollectActorIds(JsonElement report, string name, string? server)
    {
        var ids = new HashSet<int>();
        if (report.TryGetPath(out var actors, "masterData", "actors") && actors.ValueKind == JsonValueKind.Array)
        {
            foreach (var actor in actors.EnumerateArray())
            {
                if (string.Equals(actor.GetStringOrNull("name"), name, StringComparison.Ordinal)
                    && OnServer(actor, server)
                    && actor.GetNumberOrNull("id") is { } id)
                {
                    ids.Add((int)id);
                }
            }
        }

        return ids;
    }

    /// <summary>
    /// Whether a report actor is on <paramref name="server"/> (an FFLogs slug such as "carbuncle"), so a same-name
    /// player from another world in a shared log isn't counted, as upstream does (bc7bb6e). FFLogs gives the
    /// English server name ("Carbuncle") here, even for Korean characters, but sometimes no server at all, and a
    /// character can show up that way in their own report; those still match by name, unlike upstream, which
    /// would lose that report's pulls.
    /// </summary>
    private static bool OnServer(JsonElement actor, string? server)
    {
        if (string.IsNullOrEmpty(server) || actor.GetStringOrNull("server") is not { Length: > 0 } actorServer)
        {
            return true;
        }

        return string.Equals(ServerKey(actorServer), ServerKey(server), StringComparison.OrdinalIgnoreCase);

        // "Carbuncle" / "carbuncle", and names with spaces or hyphens in their slug form.
        static string ServerKey(string s) => s.Replace(" ", string.Empty).Replace("-", string.Empty);
    }

    /// <summary>
    /// True when the fight's <c>friendlyPlayers</c> include one of <paramref name="actorIds"/>. Returns false
    /// for an empty set (character not identifiable in this report) so an unattributable fight is never counted
    /// as the character's progression.
    /// </summary>
    private static bool FightIncludesActor(JsonElement fight, HashSet<int> actorIds)
    {
        if (actorIds.Count == 0
            || !fight.TryGetPath(out var friendly, "friendlyPlayers")
            || friendly.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var friend in friendly.EnumerateArray())
        {
            if (friend.ValueKind == JsonValueKind.Number && friend.TryGetInt32(out var actorId) && actorIds.Contains(actorId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Member indices (<c>p{i}</c> aliases) named in the path of ANY GraphQL error, transient or not.</summary>
    private static HashSet<int> GetErroredAliases(JsonElement root)
    {
        return GetErroredAliases(root, transientOnly: false);
    }

    /// <summary>
    /// From a GraphQL response root, returns the set of member alias indices (the <c>p{i}</c> in
    /// <c>characterData.p{i}</c>) whose <c>errors[]</c> entry looks like a TRANSIENT server-side failure
    /// (rate limit, timeout, 5xx, "try again") rather than the character simply not existing. A null alias
    /// caused by a transient error must be treated as a retryable fetch-failure — NOT cached as a permanent
    /// "No logs" — otherwise a real player flickers to "No logs" for the whole cache window. A null alias
    /// with no error (or a plain not-found error) stays a genuine "no data" and is cached as before,
    /// preserving the point-saving behaviour for the common not-found case.
    /// </summary>
    private static HashSet<int> GetTransientlyErroredAliases(JsonElement root)
    {
        return GetErroredAliases(root, transientOnly: true);
    }

    private static HashSet<int> GetErroredAliases(JsonElement root, bool transientOnly)
    {
        var aliases = new HashSet<int>();
        if (!root.TryGetPath(out var errors, "errors") || errors.ValueKind != JsonValueKind.Array)
        {
            return aliases;
        }

        foreach (var error in errors.EnumerateArray())
        {
            if ((transientOnly && !LooksTransient(error.GetStringOrNull("message")))
                || !error.TryGetPath(out var path, "path")
                || path.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var segment in path.EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.String
                    && segment.GetString() is { Length: > 1 } s && s[0] == 'p'
                    && int.TryParse(s.AsSpan(1), out var index))
                {
                    aliases.Add(index);
                }
            }
        }

        return aliases;
    }

    /// <summary>Heuristic: does a GraphQL error message describe a transient/retryable failure (vs a
    /// character-not-found)? Blank/unknown messages are treated as non-transient so we default to caching a
    /// no-data result rather than re-spending points chasing a name that simply isn't on FFLogs.</summary>
    private static bool LooksTransient(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        ReadOnlySpan<string> markers =
        [
            "rate limit", "ratelimit", "too many", "timeout", "timed out", "try again",
            "temporar", "internal", "unexpected", "server error", "500", "502", "503", "504", "429",
        ];
        foreach (var marker in markers)
        {
            if (message.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
