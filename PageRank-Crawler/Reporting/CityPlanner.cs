using System.Text.RegularExpressions;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record CityPlan(CityMarket Market, IReadOnlyList<StoreSite> Locations, IReadOnlyList<StoreSite> Held,
    IReadOnlyList<SnapshotPage> Directories, IReadOnlyList<SnapshotPage> LocalPages, IReadOnlyList<StoreLink> Links)
{
    public LocalIntentEvidence Intent { get; init; } = new();
}

internal static class CityPlanner
{
    internal static IReadOnlyList<CityPlan> Build(RunSnapshot run, IReadOnlyList<StoreSite> sites)
    {
        var groups = sites.Where(s => s.Market != null).ToLookup(s => s.Market!);
        if (groups.Count == 0) return [];
        var keywords = new LocalKeywords(run, groups.Select(g => g.Key), sites);
        var markets = groups.SelectMany(g => Names(g.Key).Select(name => (name, g.Key)))
            .ToLookup(t => t.name, t => t.Key);
        var pages = run.Pages.ToDictionary(p => p.Url);
        var links = NeighborhoodPlanner.ResolveLinks(run, pages).ToLookup(e => e.From);
        var singles = sites.Where(s => !s.CanBeDirectory)
            .Select(s => s.Url).ToHashSet();
        var coverage = run.Pages.Where(p => !singles.Contains(p.Url) && !p.GscOnly && p.StatusCode == 200 &&
                p.Indexable && !p.CanonicalDiffers && (p.Canonical == "" || p.Canonical == p.Url) &&
                p.Redirects.Count == 0 && (p.FinalUrl == "" || p.FinalUrl == p.Url) && NeighborhoodInputs.Internal(run, p.Url))
            .OrderBy(p => p.Url, StringComparer.Ordinal)
            .ToLookup(p => Classify(p, markets));

        var plans = new List<CityPlan>();
        foreach (var group in groups.OrderBy(g => g.Key.City, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Region, StringComparer.Ordinal).ThenBy(g => g.Key.Country, StringComparer.Ordinal))
        {
            var eligible = group.Where(s => s.Eligible).DistinctBy(s => s.Id).DistinctBy(s => s.Url).ToArray();
            var held = group.Where(s => !s.Eligible).ToArray();
            var sources = coverage[(group.Key, true)].ToArray();
            var recommendations = sources.Select(p => p.Url).DefaultIfEmpty("")
                .SelectMany(source => eligible.Select(site => NeighborhoodPlanner.Recommend(source, site, links))).ToArray();
            plans.Add(new(group.Key, eligible, held, sources, coverage[(group.Key, false)].ToArray(), recommendations)
                { Intent = keywords.Evidence(group.Key, "", eligible) });
        }
        return plans;
    }

    private static IEnumerable<string> Names(CityMarket market)
    {
        yield return market.City;
        yield return $"{market.City} {market.Region}";
        yield return $"{market.City} {market.Region} {market.Country}";
    }

    // Match a complete phrase, never York in New York. A second heading may
    // qualify an ambiguous name, but conflicting markets cannot establish a match.
    private static (CityMarket? Market, bool Directory) Classify(SnapshotPage page, ILookup<string, CityMarket> markets)
    {
        const string noun = @"(?:LOCATIONS|STORES|BRANCHES|OFFICES|CLINICS|DIRECTORY|STORE LOCATOR)";
        var parts = new[] { page.Title, page.H1 }.SelectMany(h => Regex.Split(h, @"[|:–—]|\s-\s"))
            .Select(s => NeighborhoodInputs.Normalize(s.Replace(',', ' '))).Where(s => s.Length > 0);
        HashSet<CityMarket>? matches = null;
        bool directory = false;
        foreach (var part in parts)
        {
            // Only a leading or trailing directory label qualifies. Prose ending
            // in "stores in <city>" can describe an announcement or closure.
            var label = Regex.Replace(part, $@"^{noun} (?:IN )?| {noun}$", "");
            var directoryLabel = label != part;
            if (Regex.IsMatch(part, $"^{noun}$")) directory = true;
            // A local title can indicate existing coverage, even without directory evidence.
            // Only directory pages are sources for link recommendations.
            if (!directoryLabel && !markets.Contains(label))
            {
                var at = part.LastIndexOf(" IN ", StringComparison.Ordinal);
                if (at >= 0) label = part[(at + 4)..];
            }
            if (!markets.Contains(label)) continue;
            if (directoryLabel) directory = true;
            if (matches == null) matches = markets[label].ToHashSet();
            else matches.IntersectWith(markets[label]);
        }
        return matches?.Count == 1 ? (matches.Single(), directory) : default;
    }
}
