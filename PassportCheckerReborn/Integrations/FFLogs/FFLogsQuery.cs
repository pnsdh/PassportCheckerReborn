using Lumina.Excel.Sheets;
using PassportCheckerReborn.Players;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace PassportCheckerReborn.Integrations.FFLogs;

internal static class FFLogsQuery
{
    private static Dictionary<string, string>? RegionByWorld;

    // KR worlds (한국 data center) — keyed by the Korean world name the KR client reports.
    // Values are the English FFLogs server slugs; region is always "KR".
    // e.g. https://ko.fflogs.com/character/kr/moogle/<name>
    private static readonly Dictionary<string, string> KrWorldSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["모그리"] = "moogle",
        ["초코보"] = "chocobo",
        ["카벙클"] = "carbuncle",
        ["톤베리"] = "tonberry",
        ["펜리르"] = "fenrir",
    };

    public static Dictionary<int, string> BuildCharacterSelectors(IReadOnlyList<PartyMemberInfo> members, IEnumerable<int> indices)
    {
        var selectors = new Dictionary<int, string>();
        foreach (var i in indices)
        {
            if (!string.IsNullOrEmpty(members[i].Name) && GetFFLogsServer(members[i].World) is { } server)
            {
                selectors[i] = CharacterSelector(members[i].Name, server);
            }
        }

        return selectors;
    }

    public static string BuildCharacterQuery(Dictionary<int, string> selectors, string fields)
    {
        return BuildCharacterQuery(selectors, _ => fields);
    }

    /// <summary>Like <see cref="BuildCharacterQuery(Dictionary{int, string}, string)"/>, with fields that differ per member.</summary>
    public static string BuildCharacterQuery(Dictionary<int, string> selectors, Func<int, string> fieldsFor)
    {
        var sb = new StringBuilder("{ characterData { ");
        var first = true;
        foreach (var selector in selectors)
        {
            if (!first)
            {
                sb.Append(' ');
            }

            first = false;
            sb.Append($"p{selector.Key}: {selector.Value} {{ {fieldsFor(selector.Key)} }}");
        }

        sb.Append(" } }");
        return sb.ToString();
    }

    public static string EncounterArguments(int encounterId)
    {
        return FFLogsEncounters.TryGetDifficulty(encounterId, out var difficulty)
            ? $"encounterID: {encounterId}, difficulty: {difficulty}"
            : $"encounterID: {encounterId}";
    }

    public static string EscapeGraphQL(string input)
    {
        return input.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    /// <summary>
    /// Builds the FFLogs character-page URL directly from a name + world — no API call, so it costs zero
    /// rate-limit points. Returns <c>null</c> when the world can't be mapped to a server.
    /// Works for KR too (e.g. <c>.../character/kr/moogle/&lt;name&gt;</c>).
    /// </summary>
    public static string? GetCharacterPageUrl(string playerName, string worldName)
    {
        if (string.IsNullOrWhiteSpace(playerName) || GetFFLogsServer(worldName) is not { } server)
        {
            return null;
        }

        return $"https://www.fflogs.com/character/{server.Region.ToLowerInvariant()}/{server.Slug}/{Uri.EscapeDataString(playerName)}";
    }

    private static string CharacterSelector(string name, (string Slug, string Region) server)
    {
        return $@"character(name: ""{EscapeGraphQL(name)}"", serverSlug: ""{EscapeGraphQL(server.Slug)}"", serverRegion: ""{server.Region}"")";
    }

    /// <summary>
    /// Maps an FFXIV home-world name to the FFLogs server slug and region, or <c>null</c> for a blank name.
    /// </summary>
    public static (string Slug, string Region)? GetFFLogsServer(string worldName)
    {
        if (string.IsNullOrWhiteSpace(worldName))
        {
            return null;
        }

        // Korean worlds report their name in Korean (e.g. "모그리"); FFLogs expects the English server slug
        // ("moogle") with region "KR". Checked first: keying on the Korean name can't collide with the English
        // names of the global worlds that share a slug (Moogle/Carbuncle/Chocobo/Tonberry/Fenrir).
        if (KrWorldSlugs.TryGetValue(worldName, out var krSlug))
        {
            return (krSlug, "KR");
        }

        var regions = LazyInitializer.EnsureInitialized(ref RegionByWorld, BuildRegionLookup);
        return (worldName.ToLowerInvariant(), regions.GetValueOrDefault(worldName, "NA"));
    }

    private static Dictionary<string, string> BuildRegionLookup()
    {
        var regions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var world in Plugin.DataManager.GetExcelSheet<World>())
        {
            var region = world.DataCenter.ValueNullable?.Region.RowId switch
            {
                1 => "JP",
                3 => "EU",
                4 => "OC",
                _ => null,
            };

            if (region != null)
            {
                regions[world.Name.ToString()] = region;
            }
        }

        return regions;
    }
}
