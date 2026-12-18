using static PageRank_Crawler.Reporting.LocalKeywords;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record StoreSelection(double RadiusMiles, int WithinTwo,
    IReadOnlyList<(StoreSite Site, double Miles)> Candidates, IReadOnlyList<(StoreSite Site, double Miles)> Held)
{
    public int LocationCount { get; init; } = 3;
    public double MaxRadiusMiles { get; init; } = 5;
    public IReadOnlyList<string> CandidateIds => Candidates.Select(c => c.Site.Id).ToArray();
}

internal sealed record StoreLink(string From, string To, string Anchor, string Status, string Evidence);

internal sealed record NeighborhoodPlan(NeighborhoodArea Area, bool Automatic, StoreSelection Selection,
    string ParentUrl, string CoverageUrl, string Coverage, IReadOnlyList<StoreLink> Links,
    IReadOnlyDictionary<string, int> Overlap, string Decision, string Rationale, string Demand, LocalEvidence? Local,
    IReadOnlyList<GscQueryRow> Queries, string QuerySource)
{
    public LocalIntentEvidence Intent { get; init; } = new();
    public bool Manual => Area.Manual || Area.Selected;
    public IReadOnlyList<string> CandidateIds => Selection.CandidateIds;
    public double RadiusMiles => Selection.RadiusMiles;
}

internal static class NeighborhoodPlanner
{
    internal static StoreSelection Select(IReadOnlyList<(StoreSite Site, double Miles)> distances,
        double radiusMiles = 5, int locationCount = 3)
    {
        var nearby = distances.Where(d => d.Miles >= 0 && d.Miles <= radiusMiles)
            .OrderBy(d => d.Miles).ThenBy(d => d.Site.Id, StringComparer.Ordinal)
            .ThenBy(d => d.Site.Url, StringComparer.Ordinal).ToArray();
        var suitable = nearby.Where(d => d.Site.Eligible)
            .DistinctBy(d => d.Site.Id).DistinctBy(d => d.Site.Url).ToArray();
        var radius = suitable.Length < locationCount ? radiusMiles
            : Math.Max(Math.Min(2, radiusMiles), suitable[locationCount - 1].Miles);
        return new(radius, suitable.Count(d => d.Miles <= 2), suitable.Take(locationCount).ToArray(),
            nearby.Where(d => !d.Site.Eligible).ToArray())
            { LocationCount = locationCount, MaxRadiusMiles = radiusMiles };
    }

    internal static double Miles(NeighborhoodArea area, StoreSite site)
    {
        const double radians = Math.PI / 180;
        double lat = site.Latitude!.Value, lon = site.Longitude!.Value;
        var h = Math.Pow(Math.Sin((lat - area.Latitude) * radians / 2), 2)
            + Math.Cos(area.Latitude * radians) * Math.Cos(lat * radians)
            * Math.Pow(Math.Sin((lon - area.Longitude) * radians / 2), 2);
        return 2 * 3958.8 * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }

    // A generic mention in a sentence (e.g. a closure announcement) is not directory evidence.
    private static bool DirectoryHeading(SnapshotPage page) =>
        new[] { page.Title, page.H1 }.SelectMany(text => text.Split('|', '–', '—', ':'))
            .Select(Words).Any(text => text is "locations" or "stores" or "branches" or "offices" or "clinics" or "directory"
                || text.EndsWith(" locations", StringComparison.Ordinal)
                || text.EndsWith(" stores", StringComparison.Ordinal) || Contains(text, "store locator")
                || Contains(text, "locations in") || Contains(text, "stores in"));

    private static string Demand(RunSnapshot run, GscQueryRow[] rows)
    {
        if (!run.GscImported) return "Unknown — no GSC import";
        var evidence = new List<string>();
        foreach (var scope in rows.GroupBy(r => r.Page.Length == 0))
        {
            var example = scope.OrderByDescending(r => r.Impressions).First();
            var label = scope.Key ? "Property only" : "Page attributed";
            evidence.Add($"{label} ({scope.Count()} rows): {scope.Sum(q => q.Impressions)} impressions, " +
                $"{scope.Sum(q => q.Clicks)} clicks. Top: {example.Query} {example.Page}".TrimEnd());
        }
        if (rows.Length == 0) evidence.Add(run.Keywords.Count == 0
            ? "Unknown — no saved keywords" : "Unknown — no unambiguous local query matching saved keywords");
        evidence.Add(QuerySource(run));
        return string.Join("\n", evidence);
    }

    internal sealed record Edge(string From, string To, bool Redirect, string Evidence);

    internal static IEnumerable<Edge> ResolveLinks(RunSnapshot run, Dictionary<string, SnapshotPage> pages)
    {
        foreach (var link in run.Links.Where(l => !l.External))
        {
            var path = new List<string> { link.To };
            while (pages.TryGetValue(path[^1], out var page))
            {
                foreach (var hop in page.Redirects)
                    if (hop.From == path[^1] && !path.Contains(hop.To)) path.Add(hop.To);
                if (page.FinalUrl.Length > 0 && !path.Contains(page.FinalUrl)) path.Add(page.FinalUrl);
                if (path[^1] == page.Url) break;
            }
            var note = link.Nofollow ? " (nofollow)" : "";
            yield return new(link.From, path[^1], path.Count > 1, $"{link.AnchorText}{note} → {string.Join(" → ", path)}");
        }
    }

    internal static StoreLink Recommend(string source, StoreSite site, ILookup<string, Edge> links)
    {
        var anchor = site.Address.Length == 0 ? "Verify street address" : $"{site.Brand} — {site.Address}";
        if (source == "") return new("", site.Url, anchor, "Unknown", "Identify an internal source page first.");
        if (source == site.Url) return new(source, site.Url, anchor, "Same page", "No self-link needed.");
        if (!links.Contains(source))
            return new(source, site.Url, anchor, "Unknown", "No outgoing internal links saved for this source.");
        var existing = links[source].Where(l => l.To == site.Url).ToArray();
        if (existing.Length == 0)
            return new(source, site.Url, anchor, "Missing", "No matching internal link in the saved crawl.");
        return new(source, site.Url, anchor, existing.Any(l => !l.Redirect) ? "Existing" : "Redirect",
            string.Join("\n", existing.Select(l => l.Evidence).Distinct()));
    }

    internal static IReadOnlyList<NeighborhoodPlan> Build(RunSnapshot run, NeighborhoodInputs inputs,
        IReadOnlyList<StoreSite> stores)
    {
        if (inputs.Areas.Count == 0) return [];
        var points = stores.Where(s => s.Latitude.HasValue && s.Longitude.HasValue).ToArray();
        var areas = inputs.Areas.Select(area =>
        {
            var distances = points.Select(s => (Site: s, Miles: Miles(area, s))).Where(d => d.Miles <= inputs.RadiusMiles).ToArray();
            var selection = Select(distances, inputs.RadiusMiles, inputs.LocationCount);
            var automatic = area.Imported && selection.Candidates.Count > 0;
            return (area, automatic, selection, distances);
        }).Where(x => x.automatic || x.area.Manual || x.area.Selected).ToArray();

        var keywords = new LocalKeywords(run, inputs.Areas.Select(Market), stores, inputs.Areas);
        var byStore = areas.SelectMany(a => a.selection.CandidateIds.Select(id => (id, a.area.Id)))
            .ToLookup(x => x.id, x => x.Id);
        var pages = run.Pages.ToDictionary(p => p.Url);
        var links = ResolveLinks(run, pages).ToLookup(e => e.From);
        var storeUrls = stores.Where(s => !s.Reason.Contains("Directory or multiple businesses"))
            .Select(s => s.Url).ToHashSet();
        var directories = run.Pages.Where(p => !storeUrls.Contains(p.Url) && !p.GscOnly && p.StatusCode == 200
            && p.Indexable && !p.CanonicalDiffers && (p.Canonical == "" || p.Canonical == p.Url)
            && p.Redirects.Count == 0 && (p.FinalUrl == "" || p.FinalUrl == p.Url)
            && NeighborhoodInputs.Internal(run, p.Url))
            .Select(p =>
            {
                var text = Words($"{p.Title} {p.H1}");
                var market = keywords.HeadingMarket(text);
                var names = keywords.HeadingAreas(text);
                return (Page: p, Market: market, Names: names,
                    Directory: DirectoryHeading(p), Relevant: names.Length > 0 && keywords.RelevantHeading(text, market, names),
                    Destinations: links[p.Url].Select(e => e.To).Distinct().ToArray());
            }).Where(d => d.Directory || d.Names.Length > 0).ToArray();
        var plans = new List<NeighborhoodPlan>();
        foreach (var (area, automatic, selection, distances) in areas)
        {
            var key = Key(Market(area));
            var name = Words(area.Name);
            var local = inputs.LocalEvidence.SingleOrDefault(e => e.AreaId == area.Id);
            var ids = selection.CandidateIds;
            var overlap = ids.SelectMany(id => byStore[id]).Where(id => id != area.Id)
                .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
            var nearby = distances.Where(d => d.Site.Eligible).Select(d => d.Site).ToArray();
            var urls = nearby.Select(s => s.Url).ToHashSet();
            var relevant = directories.Where(d => (d.Market == key && d.Directory) ||
                    ((d.Market == key || d.Market == null) && d.Names.Contains(name)))
                .Select(d => (d.Page, d.Market, d.Names, d.Directory, d.Relevant, Count: d.Destinations.Count(urls.Contains)))
                .OrderByDescending(d => d.Count).ThenBy(d => d.Page.Url, StringComparer.Ordinal).ToArray();
            var parent = relevant.FirstOrDefault(d => d.Market == key && d.Directory
                && (local == null || d.Page.Url == local.ParentUrl)).Page;
            // An area-only guide can still serve this market when its links confirm the nearby stores.
            // If the market cannot be resolved, don't recommend creating a potentially duplicate page.
            var possible = relevant.Where(d => d.Names.Contains(name) && (d.Relevant || d.Count > 0)).ToArray();
            var guides = possible.Where(d => d.Names.Length == 1 && (d.Count > 0
                    ? d.Market == key || keywords.UniqueArea(name)
                    : d.Market == key && keywords.MatchesGuide(d.Page, key, name)))
                .Select(d => d.Page).ToArray();
            var titles = nearby.Where(s => pages.TryGetValue(s.Url, out var page)
                    && Contains(Words(page.Title), name)
                    && keywords.HeadingMarket(Words($"{page.Title} {s.Address}")) == key)
                .Select(s => pages[s.Url]);
            var coverage = guides.Concat(titles).DistinctBy(p => p.Url).ToArray();
            var sources = coverage.Select(p => p.Url).Append(parent?.Url ?? "").Where(s => s != "").Distinct();
            var recommendations = sources.DefaultIfEmpty("").SelectMany(source =>
                selection.Candidates.Select(d => Recommend(source, d.Site, links))).ToArray();
            var intent = keywords.Evidence(Market(area), area.Name,
                area.CoordinateConflict ? [] : selection.Candidates.Select(c => c.Site));
            var rows = intent.Queries!;
            var missing = new List<string>();
            if (coverage.Length == 0 && possible.Length > 0)
                missing.Add($"check the market served by {possible[0].Page.Url}");
            if (area.CoordinateConflict) missing.Add("resolve conflicting reference points");
            if (ids.Count == 0) missing.Add($"verify a suitable location within {inputs.RadiusMiles:g} miles");
            if (!rows.Any(q => q.Impressions > 0 || q.Clicks > 0)) missing.Add("confirm positive local search demand");
            if (parent == null) missing.Add("verify a relevant, indexable parent directory");
            if (local == null) missing.Add("document a verified local difference");
            if (ids.Count > 0 && overlap.Values.Contains(ids.Count)) missing.Add("distinguish the same store selection");
            var improve = coverage.Length > 0 && !area.CoordinateConflict && ids.Count > 0;
            var guideUrls = guides.Select(g => g.Url).ToHashSet();
            var duplicate = improve && guideUrls.Count > 1 && run.Duplicates.Any(d =>
                d.Url != d.OtherUrl && guideUrls.Contains(d.Url) && guideUrls.Contains(d.OtherUrl));
            var decision = duplicate ? "Consolidate" : improve ? "Improve" : missing.Count == 0 ? "Create" : "Defer";
            var reason = duplicate ? "Review the near-duplicate guides for this area. Preserve distinct local details before merging."
                : improve ? "Existing coverage names this area. Review the links and local details."
                : decision == "Create" ? "Local search demand and a verified difference have no matching guide or store title."
                : "Before creating a guide, " + string.Join(" and ", missing) + ".";
            plans.Add(new(area, automatic, selection, parent?.Url ?? "", coverage.FirstOrDefault()?.Url ?? "",
                string.Join("\n", coverage.Select(p => $"{p.Title} — {p.Url}")), recommendations, overlap,
                decision, reason, Demand(run, rows), local, rows, QuerySource(run)) { Intent = intent });
        }
        return plans;
    }
}
