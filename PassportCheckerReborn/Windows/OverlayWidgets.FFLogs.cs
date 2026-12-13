using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Players;
using System;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

internal static partial class OverlayWidgets
{
    /// <summary>
    /// Renders the FFLogs cell for a member — the single source of truth shared by both overlays. Handles
    /// lookup failure, the unmapped zone-average fallback, multi-phase (P1/P2), single clears, progression,
    /// and no-logs. The caller is responsible for the "still loading" and private-slot cases.
    /// </summary>
    public static void FFLogsCell(EncounterParseResult? result, PartyMemberInfo member)
    {
        ImGui.AlignTextToFramePadding();

        if (result is null || !result.HasData)
        {
            if (result?.LookupFailed == true)
            {
                LookupFailed();
            }
            else if (result?.CharacterNotFound == true)
            {
                NotOnFFLogs();
            }
            else if (result?.RankingsHidden == true)
            {
                RankingsHidden();
            }
            else
            {
                NoLogs(result);
            }

            return;
        }

        if (!result.IsEncounterSpecific)
        {
            // Unmapped duty: the only signal we have is the character's current-tier average.
            if (result.BestParse.HasValue)
            {
                // Upstream's wording and tooltip (bc7bb6e).
                ParseTemplate(Loc.T("Latest zone average {0}%"), result.BestParse.Value);
                if (ImGui.IsItemHovered())
                {
                    M3Tooltip.Show(Loc.T("FF Logs uses the latest unfrozen zone and its latest partition."));
                }
            }
            else
            {
                MutedText(Loc.T("N/A"));
            }

            return;
        }

        var hasMultiPhaseData = result.Phase1TotalKills.HasValue ||
                                result.Phase2TotalKills.HasValue ||
                                result.Phase1BestParse.HasValue ||
                                result.Phase2BestParse.HasValue ||
                                result.Phase2LowestBossHpPct.HasValue;

        if (hasMultiPhaseData)
        {
            // Both phases on ONE line, compact: "P1 30킬 95.0%   P2 14킬 90.0%". Each phase keeps its own kill
            // count and parse/progression (P1 and P2 usually differ), but the per-job icon + best-on-a-different-
            // job are dropped here — showing them for both phases would make the line too wide.
            PhaseCompact("P1", result.Phase1Result);
            ImGui.SameLine(0f, M3.Space3);
            PhaseCompact("P2", result.Phase2Result);
        }
        else if (result.TotalKills > 0)
        {
            ClearedCell(result, member);
        }
        else if (result.LowestBossHpPct.HasValue)
        {
            Progression(result);
        }
        else
        {
            NoLogs(result);
        }
    }

    /// <summary>
    /// A muted "No logs". Where FFLogs doesn't record progression for the duty, a tooltip says that only
    /// clears are shown, so it isn't read as "never attempted".
    /// </summary>
    private static void NoLogs(EncounterParseResult? result)
    {
        MutedText(Loc.T("No logs"));
        if (result?.ProgressionNotTracked == true && ImGui.IsItemHovered())
        {
            M3Tooltip.Show(Loc.T("FFLogs doesn't record progression for this duty, so only clears are shown."));
        }
    }

    /// <summary>
    /// FFLogs' own percentile colours. These stay fixed rather than following the theme, so parses
    /// read the way players already know them.
    /// </summary>
    public static Vector4 ParseColor(double percentile) => percentile switch
    {
        >= 99 => new Vector4(0.898f, 0.800f, 0.502f, 1.0f),  // Gold (99+)
        >= 95 => new Vector4(0.894f, 0.510f, 0.200f, 1.0f),  // Orange (95-98)
        >= 75 => new Vector4(0.635f, 0.282f, 0.808f, 1.0f),  // Purple (75-94)
        >= 50 => new Vector4(0.118f, 0.392f, 1.000f, 1.0f),  // Blue (50-74)
        >= 25 => new Vector4(0.118f, 0.784f, 0.118f, 1.0f),  // Green (25-49)
        _ => new Vector4(0.600f, 0.600f, 0.600f, 1.0f),  // Grey (<25)
    };

    /// <summary>One phase of a two-phase fight, compact: "P1 &lt;kills&gt;킬 &lt;parse&gt;%", "P1 &lt;pct&gt;% 전멸", or "P1 기록 없음".</summary>
    private static void PhaseCompact(string label, EncounterParseResult? phase)
    {
        MutedText(label);
        ImGui.SameLine();

        if (phase is { LookupFailed: true, HasData: false })
        {
            LookupFailed();
            return;
        }

        if (phase is null || !phase.HasData)
        {
            MutedText(Loc.T("No logs"));
            return;
        }

        if (phase.TotalKills > 0)
        {
            ImGui.TextColored(M3.Scheme.Success, string.Format(Loc.T("Cleared {0}X"), phase.TotalKills));
            if (phase.BestParse.HasValue)
            {
                ImGui.SameLine();
                ImGui.TextColored(ParseColor(phase.BestParse.Value), $"{phase.BestParse.Value:F1}%");
            }
        }
        else if (phase.LowestBossHpPct.HasValue)
        {
            ImGui.TextColored(M3.Scheme.Warning, string.Format(Loc.T("{0}% wipe"), phase.LowestBossHpPct.Value.ToString("F1")));
            IncompleteProgressionTooltip(phase);
        }
        else
        {
            MutedText(Loc.T("No logs"));
        }
    }

    /// <summary>Single-encounter clear: "Cleared NX" + current-job parse (icon), "-%", or nothing for a non-combat job.</summary>
    private static void ClearedCell(EncounterParseResult result, PartyMemberInfo member)
    {
        var s = M3.Scheme;
        var clearedText = string.Format(Loc.T("Cleared {0}X"), result.TotalKills);
        var spec = Jobs.GetFFLogsSpec(member.JobAbbreviation);

        if (result.CurrentJobBestParse.HasValue)
        {
            // "46킬 · [current job icon] 1%" — the icon makes clear the % is for the job they're bringing.
            ImGui.TextColored(s.Success, clearedText + " ·");
            ImGui.SameLine();
            JobIconInline(member.JobAbbreviation, Jobs.GetIconIdForFFLogsSpec(spec));
            ImGui.SameLine();
            ImGui.TextColored(ParseColor(result.CurrentJobBestParse.Value), $"{result.CurrentJobBestParse.Value:F1}%");
        }
        else if (spec is not null)
        {
            // Combat job that cleared but has no ranked parse for this fight: clear + [icon] -%.
            ImGui.TextColored(s.Success, clearedText + " ·");
            ImGui.SameLine();
            JobIconInline(member.JobAbbreviation, Jobs.GetIconIdForFFLogsSpec(spec));
            ImGui.SameLine();
            MutedText("-%");
        }
        else
        {
            // Non-combat job (crafter/gatherer): no combat parse to show — just the clear, plus the best
            // parse on a real job (via BestParseOnDifferentJob below).
            ImGui.TextColored(s.Success, clearedText);
        }

        BestParseOnDifferentJob(result, member);
    }

    /// <summary>
    /// Draws a no-kill progression pull, always tagged as a wipe so it can't be mistaken for a parse
    /// percentile. Phased fights read "P3 8.8% 전멸"; phase-less fights read "8.8% 전멸".
    /// </summary>
    private static void Progression(EncounterParseResult result)
    {
        if (!result.LowestBossHpPct.HasValue)
        {
            return;
        }

        var wipe = string.Format(Loc.T("{0}% wipe"), result.LowestBossHpPct.Value.ToString("F1"));
        var text = result.ProgLastPhase is int ph && ph >= 2 ? $"P{ph} {wipe}" : wipe;
        ImGui.TextColored(M3.Scheme.Warning, text);
        IncompleteProgressionTooltip(result);
    }

    /// <summary>
    /// For a best pull read while some of the character's reports couldn't be attributed (as upstream's "Best
    /// known pull"): says a better pull may be missing; the next lookup reads it again.
    /// </summary>
    private static void IncompleteProgressionTooltip(EncounterParseResult result)
    {
        if (result.LookupFailed && ImGui.IsItemHovered())
        {
            M3Tooltip.Show(Loc.T("Some FFLogs wipe data was unavailable, so this is the best pull found so far."));
        }
    }

    /// <summary>A muted "Not on FFLogs" marker, distinct from "No logs", explaining what it can mean.</summary>
    private static void NotOnFFLogs()
    {
        MutedText(Loc.T("Not on FFLogs"));
        if (ImGui.IsItemHovered())
        {
            M3Tooltip.Show(Loc.T("FFLogs has no character with this name on this server. They may never have uploaded a log, or renamed or changed servers recently."));
        }
    }

    /// <summary>A muted "Logs hidden" marker for a character whose FFLogs rankings are private.</summary>
    private static void RankingsHidden()
    {
        MutedText(Loc.T("Logs hidden"));
        if (ImGui.IsItemHovered())
        {
            M3Tooltip.Show(Loc.T("This character has made their FFLogs rankings private, so clears can't be shown."));
        }
    }

    /// <summary>A "Lookup failed" marker (distinct from muted "No logs") with a retry hint tooltip.</summary>
    private static void LookupFailed()
    {
        ImGui.TextColored(M3.Scheme.Error, Loc.T("Lookup failed"));
        if (ImGui.IsItemHovered())
        {
            M3Tooltip.Show(Loc.T("FFLogs lookup failed (network or rate limit) — refresh to retry."));
        }
    }

    /// <summary>
    /// Renders a localized "…{0}%" parse template with only the percentage (and its trailing "%") tinted by
    /// parse grade; the surrounding descriptive label stays muted. Falls back to a fully-coloured string if
    /// the template has no <c>{0}</c> placeholder.
    /// </summary>
    private static void ParseTemplate(string template, double pct)
    {
        var placeholder = template.IndexOf("{0}", StringComparison.Ordinal);
        var pctText = pct.ToString("F1");

        if (placeholder < 0)
        {
            ImGui.TextColored(ParseColor(pct), string.Format(template, pctText));
            return;
        }

        MutedText(template[..placeholder]);
        ImGui.SameLine(0f, 0f);
        ImGui.TextColored(ParseColor(pct), pctText + template[(placeholder + 3)..]);
    }

    /// <summary>
    /// If the overall best parse is on a different job from the member's current job, draws it after
    /// the current result with that job's icon. Draws nothing when the current job is the best job.
    /// </summary>
    private static void BestParseOnDifferentJob(EncounterParseResult result, PartyMemberInfo member)
    {
        if (!result.BestParse.HasValue || result.BestParseJobAbbreviation == null)
        {
            return;
        }

        if (string.Equals(result.BestParseJobAbbreviation, member.JobAbbreviation, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (result.CurrentJobBestParse.HasValue && result.BestParse.Value <= result.CurrentJobBestParse.Value)
        {
            return;
        }

        ImGui.SameLine();
        MutedText("·");
        ImGui.SameLine();
        JobIconInline(result.BestParseJobAbbreviation, result.BestParseJobIconId);
        ImGui.SameLine();
        ImGui.TextColored(ParseColor(result.BestParse.Value), $"{result.BestParse.Value:F1}%");
    }

    /// <summary>A text-sized job icon on the current line, or a "[ABBR]" text fallback. Caller handles SameLine.</summary>
    private static void JobIconInline(string jobAbbreviation, uint? iconId)
    {
        var texture = iconId.HasValue ? GetIconTexture(iconId.Value) : null;
        if (texture is not null)
        {
            InlineIcon(texture);
        }
        else
        {
            ImGui.TextColored(M3.Scheme.Tertiary, $"[{jobAbbreviation}]");
        }
    }
}
