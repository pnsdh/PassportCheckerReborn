using Dalamud.Interface.Utility.Raii;
using System.Numerics;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private const string RepoUrl = "https://github.com/pnsdh/PassportCheckerReborn";

    // This Custom build's own contact, not upstream's Discord, so its issues aren't taken to upstream.
    private const string DiscordUrl = "https://discord.gg/R75tq68bA9";
    private const string DiscordLabel = "Contact (Discord)";
    private const string RepoLabel = "Source code";

    // Ko-fi goes to the upstream team (FFXIV-CombatReborn), not to this fork; the tooltip says so.
    private const string KofiLabel = "Support the original developers on Ko-fi";

    private const string CidClearPopupId = "###cid_clear_confirm";

    private void DrawAboutPage()
    {
        var s = M3.Scheme;

        using (M3Card.Begin("about_hero", null, style: M3CardStyle.Elevated))
        {
            using (ImRaii.PushFont(M3.TitleLarge))
            using (ImRaii.PushColor(ImGuiCol.Text, M3.TextColor(s.Primary)))
            {
                ImGui.TextWrapped("Passport Checker Reborn (Custom)");
            }

            ImGui.Dummy(new Vector2(0f, M3.Space1));

            using (ImRaii.PushColor(ImGuiCol.Text, M3.TextColor(s.OnSurfaceVariant)))
            {
                ImGui.TextWrapped(Loc.T(
                    "An open-source alternative to the PFFinder plugin. It shows a member info overlay beside " +
                    "Party Finder listings, looks up prog points on Tomestone.gg and FFLogs, and adds " +
                    "quality-of-life improvements to the Party Finder."));
            }

            ImGui.Dummy(new Vector2(0f, M3.Space2));

            _ = M3Widgets.Pill("##about_version", $"v{Plugin.Version}", s.Primary, FontAwesomeIcon.CodeBranch);
            ImGui.SameLine(0f, M3.Space1);
            _ = M3Widgets.Pill("##about_author", "The Combat Reborn Team - LTS", s.Tertiary, FontAwesomeIcon.Users);

            ImGui.Dummy(new Vector2(0f, M3.Space2));

            var flow = new M3Flow(M3.Space2, ImGui.GetContentRegionAvail().X - M3Card.RightInset);

            // Upstream's M3Support.KofiButton, with this build's label and tooltip.
            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.MugHot, KofiLabel));
            if (M3Widgets.Button("##about_kofi", KofiLabel, M3ButtonStyle.Filled, FontAwesomeIcon.MugHot,
                    tooltip: "Goes to the original Passport Checker Reborn team (The Combat Reborn Team), not to the maintainer of this Custom version.",
                    accent: M3Support.KofiColor))
            {
                M3Support.OpenKofi();
            }

            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.Comments, DiscordLabel));
            if (M3Widgets.Button("##about_discord", DiscordLabel, M3ButtonStyle.Outlined, FontAwesomeIcon.Comments))
            {
                OpenUrl(DiscordUrl);
            }

            flow.Next(M3Widgets.ButtonWidth(FontAwesomeIcon.CodeBranch, RepoLabel));
            if (M3Widgets.Button("##about_repo", RepoLabel, M3ButtonStyle.Outlined, FontAwesomeIcon.CodeBranch))
            {
                OpenUrl(RepoUrl);
            }
        }

        using (M3Card.Begin("about_commands", "Commands", FontAwesomeIcon.Terminal))
        {
            CommandRow("/pcr", "Opens or closes this window. /pfchecker does the same.");
            CommandRow("/pcrparty", "Shows or hides the party list overlay.");
            CommandRow("/pcr cfg", "Lists, reads, changes or resets settings from chat.");
        }

        // What the overlays' badges and coloured text mean. Drawn here directly, so translated here.
        using (M3Card.Begin("about_markers", "Overlay markers", FontAwesomeIcon.Tags))
        {
            BadgeRow(Loc.T("Known player"), Configuration.KnownPlayers.HighlightColor,
                Loc.T("Friend, free company or linkshell member (the whole row is tinted)"), asText: true);
            BadgeRow("PT", s.Info, Loc.T("Name recovered from the PlayerTrack database"));
            BadgeRow("BL", s.Error, Loc.T("On your in-game blacklist"));
            BadgeRow(Loc.T("Private"), s.OnSurfaceVariant, Loc.T("Adventure plate is hidden"));
            BadgeRow(Loc.T("Lookup failed"), s.Error, Loc.T("FFLogs request failed — refresh to retry"), asText: true);
            BadgeRow(Loc.T("Not on FFLogs"), s.OnSurfaceVariant, Loc.T("FFLogs has no character with this name on this server"), asText: true);
            BadgeRow(Loc.T("Logs hidden"), s.OnSurfaceVariant, Loc.T("The character's FFLogs rankings are private"), asText: true);
        }

        using (M3Card.Begin("about_caches", "Caches", FontAwesomeIcon.Database))
        {
            // Resolved names are kept indefinitely by design, so guard the wipe behind SHIFT + a confirmation
            // dialog to make an accidental click impossible.
            var shiftHeld = ImGui.GetIO().KeyShift;
            if (CountButtonRow("Resolved players", "Content IDs already matched to a name and world.",
                    plugin.CidCache.Count, "##cid_clear", shiftHeld,
                    "Deletes all stored Content ID → name/world mappings and their name history from disk. " +
                    "Names are re-learned as you encounter players again.\n" +
                    "Hold SHIFT and click to enable this button."))
            {
                ImGui.OpenPopup(CidClearPopupId);
            }

            if (CountButtonRow("Blacklisted players", "Your in-game blacklist, as last read from the game.",
                    plugin.BlacklistCache.Count, "##blacklist_clear", true,
                    "Clears the saved blacklist cache, then re-reads it from the game."))
            {
                plugin.BlacklistCache.Clear();
                plugin.BlacklistMonitor.Refresh();
            }

            DrawCidClearConfirmPopup();
        }
    }

    /// <summary>Confirmation modal for wiping the resolved-name (CID) cache. Opened from the About page.</summary>
    private void DrawCidClearConfirmPopup()
    {
        var center = ImGui.GetMainViewport().GetCenter();
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

        if (!ImGui.BeginPopupModal(Loc.T("Clear cached names?") + CidClearPopupId, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.TextUnformatted(string.Format(
            Loc.T("This permanently deletes all {0} stored names and their history. This cannot be undone."),
            plugin.CidCache.Count));
        ImGui.Dummy(new Vector2(0f, M3.Space2));

        var width = 120f * M3.Scale;
        if (M3Widgets.Button("##cid_clear_confirm", "Delete", M3ButtonStyle.Danger, FontAwesomeIcon.TrashAlt, width))
        {
            plugin.CidCache.Clear();
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine(0f, M3.Space2);
        if (M3Widgets.Button("##cid_clear_cancel", "Cancel", M3ButtonStyle.Outlined, width: width))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
