using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using PassportCheckerReborn.Integrations.FFLogs;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

/// <summary>
/// Material-styled pieces shared by the member info and party list overlays. Every cell lines its
/// text up with the frame height, so rows read evenly next to job icons and badges.
/// </summary>
internal static partial class OverlayWidgets
{
    private const ImGuiTableFlags TableFlags =
        ImGuiTableFlags.BordersInnerH |
        ImGuiTableFlags.SizingFixedFit;

    public static Vector4 Muted => M3.Alpha(M3.Scheme.OnSurfaceVariant, 0.85f);

    /// <summary>The overlay title: the plugin's logo, the title, and an optional muted second line.</summary>
    public static void Header(string title, string? subtitle)
    {
        var s = M3.Scheme;
        var scale = M3.Scale;
        var start = ImGui.GetCursorScreenPos();
        // Grows with the text size.
        var iconBox = M3.FitText(28f, 5f);
        var lineGap = 1f * scale;

        Vector2 titleSize;
        using (ImRaii.PushFont(M3.TitleMedium))
        {
            titleSize = ImGui.CalcTextSize(title);
        }

        var subtitleSize = string.IsNullOrEmpty(subtitle) ? Vector2.Zero : ImGui.CalcTextSize(subtitle);
        var textHeight = titleSize.Y + (subtitleSize.Y > 0f ? lineGap + subtitleSize.Y : 0f);
        var height = MathF.Max(iconBox, textHeight);
        var textX = start.X + iconBox + M3.Space2;

        ImGui.Dummy(new Vector2(textX - start.X + MathF.Max(titleSize.X, subtitleSize.X), height));

        var drawList = ImGui.GetWindowDrawList();
        var center = new Vector2(start.X + (iconBox * 0.5f), start.Y + (height * 0.5f));
        var half = new Vector2(iconBox * 0.5f);
        M3Brand.DrawLogo(drawList, center - half, iconBox);

        var textY = start.Y + ((height - textHeight) * 0.5f);
        using (ImRaii.PushFont(M3.TitleMedium))
        {
            drawList.AddText(new Vector2(textX, textY), M3.U32(s.OnSurface), title);
        }

        if (subtitleSize.Y > 0f)
        {
            drawList.AddText(new Vector2(textX, textY + titleSize.Y + lineGap), M3.U32(Muted), subtitle);
        }
    }

    /// <summary>A muted icon and message, for when there is nothing to list.</summary>
    public static void EmptyState(FontAwesomeIcon icon, string message, string? detail = null)
    {
        LeadingIcon(icon);
        using var group = ImRaii.Group();
        ImGui.TextUnformatted(message);

        if (!string.IsNullOrEmpty(detail))
        {
            using var color = ImRaii.PushColor(ImGuiCol.Text, Muted);
            ImGui.TextUnformatted(detail);
        }
    }

    /// <summary>A muted status line with a leading icon, such as a loading notice under the table.</summary>
    public static void StatusLine(FontAwesomeIcon icon, string message)
    {
        LeadingIcon(icon);
        ImGui.TextColored(Muted, message);
    }

    /// <summary>
    /// The party list overlay's title row, with a hide button at its trailing edge. Returns true when the
    /// button was clicked.
    /// </summary>
    public static bool PartyHeader(string? dutyName, string? hideTooltip = null)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        Header(Loc.T("Party Members"), dutyName);
        var top = ImGui.GetItemRectMin().Y;
        var bottom = ImGui.GetItemRectMax().Y;
        var diameter = M3.FitText(26f, 4f);
        ImGui.SameLine(0f, M3.Space2);
        var minimumX = ImGui.GetCursorScreenPos().X;
        ImGui.SetCursorScreenPos(new Vector2(MathF.Max(minimumX, right - diameter), (top + bottom - diameter) * 0.5f));
        var clicked = M3Widgets.IconButton("##hide_party_overlay", FontAwesomeIcon.EyeSlash, hideTooltip, diameter: diameter);
        ImGuiP.GetCurrentWindow().DC.CursorMaxPos.X = minimumX + diameter;
        return clicked;
    }

    /// <summary>The "Duty" label and picker. Returns true when the selection changed.</summary>
    public static bool DutySelector(string id, ref int dutyIndex, IReadOnlyList<string> duties)
    {
        var label = Loc.T("Duty");
        var origin = ImGui.GetCursorScreenPos();
        var labelSize = ImGui.CalcTextSize(label);
        var labelY = origin.Y + ((M3Widgets.ComboHeight - labelSize.Y) * 0.5f);
        ImGui.GetWindowDrawList().AddText(new Vector2(origin.X, labelY), M3.U32(Muted), label);
        ImGui.SetCursorScreenPos(origin + new Vector2(labelSize.X + M3.Space2, 0f));
        return M3Widgets.Combo(id, ref dutyIndex, duties, 320f * M3.Scale);
    }

    /// <summary>One service's batch lookup button: its label, icon, whether it can be clicked, and its tooltip.</summary>
    public readonly record struct LookupButton(string Label, FontAwesomeIcon Icon, bool Enabled, string Tooltip)
    {
        public bool Draw(string id, float? width = null, bool transitioning = false)
        {
            return M3Widgets.Button(id, Label, M3ButtonStyle.Tonal, Icon, width, Enabled, transitioning ? null : Tooltip);
        }
    }

    /// <summary>
    /// The Tomestone lookup button. <paramref name="loaded"/> (every member already has data) shows it as done
    /// and disabled.
    /// </summary>
    public static LookupButton TomestoneLookupButton(Configuration cfg, bool loading, bool loaded = false) =>
        CreateLookupButton("Tomestone", cfg.HasTomestoneKey(), Loc.T("Tomestone API Key Needed"), loading, loaded,
            Loc.T("Add your Tomestone API key in Settings → Tomestone."));

    /// <summary>The FFLogs lookup button; see <see cref="TomestoneLookupButton"/>.</summary>
    public static LookupButton FFLogsLookupButton(Configuration cfg, bool loading, bool loaded = false) =>
        CreateLookupButton("FFLogs", cfg.HasFFLogsCredentials(), Loc.T("FFLogs API Key Needed"), loading, loaded,
            Loc.T("Add your FFLogs API client in Settings → FFLogs."));

    /// <summary>A button per enabled service, side by side. Returns which one was clicked.</summary>
    public static (bool Tomestone, bool FFLogs) LookupButtons(Configuration cfg, bool tomestoneLoading = false, bool fflogsLoading = false)
    {
        var tomestone = cfg.EnableTomestoneIntegration && TomestoneLookupButton(cfg, tomestoneLoading).Draw("##ts_all");
        if (cfg.EnableTomestoneIntegration && cfg.EnableFFLogsIntegrationOverlay)
        {
            ImGui.SameLine(0f, M3.Space2);
        }

        var fflogs = cfg.EnableFFLogsIntegrationOverlay && FFLogsLookupButton(cfg, fflogsLoading).Draw("##ff_all");
        return (tomestone, fflogs);
    }

    private static LookupButton CreateLookupButton(string name, bool configured, string unconfiguredLabel, bool loading, bool loaded, string unconfiguredTooltip)
    {
        return !configured ? new(unconfiguredLabel, FontAwesomeIcon.Key, false, unconfiguredTooltip)
            : loading ? new(name, FontAwesomeIcon.HourglassHalf, false, string.Format(Loc.T("Looking up {0} data for all players…"), name))
            : loaded ? new(name, FontAwesomeIcon.Check, false, string.Format(Loc.T("{0} data already loaded for this listing"), name))
            : new(name, FontAwesomeIcon.Search, true, string.Format(Loc.T("Look up {0} data for all players"), name));
    }

    private static void LeadingIcon(FontAwesomeIcon icon)
    {
        var start = ImGui.GetCursorScreenPos();
        var iconSize = M3Draw.MeasureIcon(icon);
        M3Draw.Icon(ImGui.GetWindowDrawList(), icon,
            new Vector2(start.X, start.Y + ((ImGui.GetTextLineHeight() - iconSize.Y) * 0.5f)), Muted);

        ImGui.SetCursorScreenPos(new Vector2(start.X + iconSize.X + M3.Space2, start.Y));
    }

    /// <summary>
    /// Begins the member table (Player, then Tomestone and FFLogs when shown) and draws its header row in the
    /// Material data-table style: small, uppercase, muted. End it with <c>ImGui.EndTable</c> when this returns true.
    /// </summary>
    public static bool BeginMemberTable(string id, bool hasTomestone, bool hasFFLogs)
    {
        // Fork: "Name" (이름) rather than upstream's "Player", which in Korean is the anonymized "Player N" label.
        ReadOnlySpan<string?> columns = [Loc.T("Name"), hasTomestone ? "Tomestone" : null, hasFFLogs ? "FFLogs" : null];
        if (!ImGui.BeginTable(id, 1 + (hasTomestone ? 1 : 0) + (hasFFLogs ? 1 : 0), TableFlags))
        {
            return false;
        }

        foreach (var column in columns)
        {
            if (column != null)
            {
                ImGui.TableSetupColumn(column, ImGuiTableColumnFlags.WidthFixed);
            }
        }

        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
        using var font = ImRaii.PushFont(M3.LabelSmall);
        using var color = ImRaii.PushColor(ImGuiCol.Text, Muted);
        foreach (var column in columns)
        {
            if (column != null)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(column.ToUpperInvariant());
            }
        }

        return true;
    }

    /// <summary>Draws the job's icon at frame height, falling back to its abbreviation.</summary>
    public static void JobIcon(string jobAbbreviation)
    {
        // Drawn by the library, as upstream does (27dbf97), once the icon has loaded.
        if (Jobs.GetIconId(jobAbbreviation) is { } iconId && GetIconTexture(iconId) is not null)
        {
            M3Widgets.GameIcon(iconId, ImGui.GetFrameHeight());
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(M3.Scheme.Tertiary, string.IsNullOrWhiteSpace(jobAbbreviation) ? "?" : jobAbbreviation);
    }

    /// <summary>
    /// A resolved member's name, linked to their FFLogs character page (built from name and world, so it costs
    /// no FFLogs API points; Tomestone has no KR data), underlined on hover like a link. Without a page it is
    /// plain text. <paramref name="drawTooltip"/>, when given, draws the hover tooltip instead of the default
    /// click hint; it is told whether the name is a link.
    /// </summary>
    public static void PlayerLink(string text, PartyMemberInfo member, Vector4? color = null, Action<bool>? drawTooltip = null)
    {
        var tone = color ?? M3.Scheme.OnSurface;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(tone, text);

        var url = FFLogsQuery.GetCharacterPageUrl(member.Name, member.World);
        if (url is null)
        {
            if (drawTooltip is not null && ImGui.IsItemHovered())
            {
                drawTooltip(false);
            }

            return;
        }

        if (ImGui.IsItemHovered())
        {
            var scale = M3.Scale;
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddLine(
                new Vector2(min.X, max.Y - (1f * scale)),
                new Vector2(max.X, max.Y - (1f * scale)),
                M3.U32(tone, 0.8f), 1f * scale);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (drawTooltip is not null)
            {
                drawTooltip(true);
            }
            else
            {
                M3Tooltip.Show(Loc.T("Click to open FFLogs page"));
            }
        }

        if (ImGui.IsItemClicked())
        {
            Util.OpenLink(url);
        }
    }

    /// <summary>
    /// A text-sized icon on a frame-aligned line. It reserves the frame height and centres the image,
    /// because an image placed directly would sit at the top of the line, above the text.
    /// </summary>
    private static void InlineIcon(IDalamudTextureWrap texture)
    {
        var frameHeight = ImGui.GetFrameHeight();
        var lineHeight = ImGui.GetTextLineHeight();
        ImGui.Dummy(new Vector2(lineHeight, frameHeight));

        var min = ImGui.GetItemRectMin() + new Vector2(0f, (frameHeight - lineHeight) * 0.5f);
        ImGui.GetWindowDrawList().AddImage(texture.Handle, min, min + new Vector2(lineHeight));
    }

    private static void MutedText(string text)
    {
        ImGui.TextColored(Muted, text);
    }

    private static IDalamudTextureWrap? GetIconTexture(uint iconId)
    {
        try
        {
            return Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).GetWrapOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
