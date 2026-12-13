using PassportCheckerReborn.Players;
using System;
using System.Collections.Generic;

namespace PassportCheckerReborn.Windows;

public partial class MemberInfoWindow
{
    /// <summary>
    /// Tooltip shown when hovering a resolved member's name (or the PT badge): the name's source,
    /// how old the cached data is, and any previous names recorded for this Content ID. Reads the
    /// in-memory CID cache — no IO.
    /// </summary>
    private void DrawNameProvenanceTooltip(PartyMemberInfo member, bool showClickHint = false)
    {
        var entry = plugin.CidCache.TryGet(member.ContentId, out var e) && e is not null ? e : null;
        var known = plugin.KnownPlayerService.GetSources(member.ContentId);
        if (entry is null && !showClickHint && known == KnownPlayerSource.None)
        {
            return;
        }

        ImGui.BeginTooltip();

        if (known != KnownPlayerSource.None)
        {
            ImGui.TextColored(Plugin.Configuration.KnownPlayerHighlightColor, KnownSourcesText(known));
            if (entry is not null || showClickHint)
            {
                ImGui.Separator();
            }
        }

        if (entry is not null)
        {
            // Source line dropped — the [PT] badge already marks PlayerTrack-sourced names, and live is the
            // default, so it was redundant.
            if (entry.LastSeen != DateTime.MinValue)
            {
                ImGui.TextUnformatted($"{Loc.T("Data age")}: {FormatAge(DateTime.UtcNow - entry.LastSeen)} ({entry.LastSeen.ToLocalTime():yyyy-MM-dd HH:mm})");
                if (DateTime.UtcNow - entry.LastSeen >= TimeSpan.FromDays(Math.Max(1, Plugin.Configuration.StaleNameThresholdDays)))
                {
                    ImGui.TextColored(OverlayWidgets.Muted, Loc.T("This name is old and may be out of date."));
                }
            }

            if (entry.PreviousNames is { Count: > 0 } previous)
            {
                ImGui.Separator();
                ImGui.TextUnformatted(Loc.T("Previously seen as:"));
                foreach (var p in previous)
                {
                    var world = string.IsNullOrEmpty(p.WorldName) ? string.Empty : $"@{p.WorldName}";
                    var when = p.SeenUntil != DateTime.MinValue
                        ? "  (" + string.Format(Loc.T("until {0}"), p.SeenUntil.ToLocalTime().ToString("yyyy-MM-dd")) + ")"
                        : string.Empty;
                    ImGui.BulletText($"{p.Name}{world}{when}");
                }
            }
        }

        if (showClickHint)
        {
            if (entry is not null)
            {
                ImGui.Separator();
            }

            ImGui.TextColored(OverlayWidgets.Muted, Loc.T("Click to open FFLogs page"));
        }

        ImGui.EndTooltip();
    }

    /// <summary>"Known player: Friend · Free Company", listing where this player is known from.</summary>
    private static string KnownSourcesText(KnownPlayerSource sources)
    {
        var parts = new List<string>(4);
        if (sources.HasFlag(KnownPlayerSource.Friend))
        {
            parts.Add(Loc.T("Friend"));
        }

        if (sources.HasFlag(KnownPlayerSource.FreeCompany))
        {
            parts.Add(Loc.T("Free Company"));
        }

        if (sources.HasFlag(KnownPlayerSource.Linkshell))
        {
            parts.Add(Loc.T("Linkshell"));
        }

        if (sources.HasFlag(KnownPlayerSource.CrossWorldLinkshell))
        {
            parts.Add(Loc.T("Cross-world Linkshell"));
        }

        return $"{Loc.T("Known player")}: {string.Join(" · ", parts)}";
    }

    private static string FormatAge(TimeSpan span)
    {
        if (span.TotalDays >= 365)
        {
            return string.Format(Loc.T("{0}y ago"), (int)(span.TotalDays / 365));
        }

        if (span.TotalDays >= 1)
        {
            return string.Format(Loc.T("{0}d ago"), (int)span.TotalDays);
        }

        if (span.TotalHours >= 1)
        {
            return string.Format(Loc.T("{0}h ago"), (int)span.TotalHours);
        }

        if (span.TotalMinutes >= 1)
        {
            return string.Format(Loc.T("{0}m ago"), (int)span.TotalMinutes);
        }

        return Loc.T("just now");
    }
}
