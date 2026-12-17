using System.Text.RegularExpressions;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record StoreSelection(double RadiusMiles, int WithinTwo,
    IReadOnlyList<(StoreSite Site, double Miles)> Candidates, IReadOnlyList<(StoreSite Site, double Miles)> Held)
{
    public IReadOnlyList<string> CandidateIds => Candidates.Select(c => c.Site.Id).ToArray();
}

internal sealed record StoreLink(string From, string To, string Anchor, string Status, string Evidence);

internal sealed record NeighborhoodPlan(NeighborhoodArea Area, bool Automatic, StoreSelection Selection,
    string ParentUrl, string CoverageUrl, string Coverage, IReadOnlyList<StoreLink> Links,
    IReadOnlyDictionary<string, int> Overlap, string Decision, string Rationale, string Demand, LocalEvidence? Local,
    IReadOnlyList<GscQueryRow> Queries, string QuerySource)
{
    public bool Manual => Area.Manual || Area.Selected;
    public IReadOnlyList<string> CandidateIds => Selection.CandidateIds;
    public double RadiusMiles => Selection.RadiusMiles;
}

internal static class NeighborhoodPlanner
{
    internal static StoreSelection Select(IReadOnlyList<(StoreSite Site, double Miles)> distances)
    {
        var nearby = distances.Where(d => d.Miles is >= 0 and <= 5)
            .OrderBy(d => d.Miles).ThenBy(d => d.Site.Id, StringComparer.Ordinal)
            .ThenBy(d => d.Site.Url, StringComparer.Ordinal).ToArray();
        var suitable = nearby.Where(d => d.Site.Eligible)
            .DistinctBy(d => d.Site.Id).DistinctBy(d => d.Site.Url).ToArray();
        return new(suitable.Length >= 3 ? Math.Max(2, suitable[2].Miles) : 5,
            suitable.Count(d => d.Miles <= 2), suitable.Take(3).ToArray(),
            nearby.Where(d => !d.Site.Eligible).ToArray());
    }

    private static double Miles(NeighborhoodArea area, StoreSite site)
    {
        const double radians = Math.PI / 180;
        double lat = site.Latitude!.Value, lon = site.Longitude!.Value;
        var h = Math.Pow(Math.Sin((lat - area.Latitude) * radians / 2), 2)
            + Math.Cos(area.Latitude * radians) * Math.Cos(lat * radians)
            * Math.Pow(Math.Sin((lon - area.Longitude) * radians / 2), 2);
        return 2 * 3958.8 * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }

    private static string Words(string text) =>
        " " + Regex.Replace(text.Normalize().ToUpperInvariant(), @"[^\p{L}\p{N}]+", " ").Trim() + " ";
    private static bool Mentions(string words, string phrase) => words.Contains(Words(phrase), StringComparison.Ordinal);
    private static bool Wash(string words) => words.Contains(" CAR WASH ") || words.Contains(" CARWASH ")
        || words.Contains(" CAR WASHES ") || words.Contains(" CARWASHES ");

    // Restrict demand to clear service searches. Unrecognized intent or a conflicting market stays unknown.
    private static readonly HashSet<string> ServiceTerms = new(StringComparer.Ordinal)
    {
        "CAR", "WASH", "WASHES", "CARWASH", "CARWASHES", "BEST", "NEAR", "ME", "IN", "AROUND", "BY",
        "OPEN", "NOW", "HOURS", "CLOSEST", "NEAREST", "AUTOMATIC", "EXPRESS", "TOUCHLESS", "SELF",
        "SERVICE", "UNLIMITED", "CHEAP", "PRICES", "LOCATIONS", "LOCATION", "THE", "AT", "24", "HOUR"
    };

    private static bool LocalIntent(string text, NeighborhoodArea area)
    {
        var qualifiers = Words($"{area.Name} {area.City} {area.Region} {area.Country}");
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => ServiceTerms.Contains(term) || qualifiers.Contains($" {term} "));
    }

    // A generic mention in a sentence (e.g. a closure announcement) is not directory evidence.
    private static bool DirectoryHeading(SnapshotPage page) =>
        new[] { page.Title, page.H1 }.SelectMany(text => text.Split('|', '–', '—', ':'))
            .Select(Words).Any(text => text.EndsWith(" LOCATIONS ", StringComparison.Ordinal)
                || text.EndsWith(" STORES ", StringComparison.Ordinal) || text.Contains(" STORE LOCATOR ")
                || text.Contains(" LOCATIONS IN ") || text.Contains(" STORES IN "));

    private static bool Market(string words, NeighborhoodArea area, IReadOnlyList<NeighborhoodArea> inventory)
    {
        if (!Mentions(words, area.City)) return false;
        foreach (var other in inventory)
        {
            if (other == area || Words(other.City) != Words(area.City)) continue;
            if (Words(area.Region) != Words(other.Region))
            {
                if (!Mentions(words, area.Region) || Mentions(words, other.Region)) return false;
            }
            else if (Words(area.Country) != Words(other.Country)
                && (!Mentions(words, area.Country) || Mentions(words, other.Country))) return false;
        }
        return true;
    }

    // A name alone cannot attribute a property query to a market.
    private static bool Matches(string words, NeighborhoodArea area, IReadOnlyList<NeighborhoodArea> inventory) =>
        Mentions(words, area.Name) && Market(words, area, inventory)
        && !inventory.Any(a => a != area && Mentions(words, a.Name) && Market(words, a, inventory));

    private static (bool Positive, string Evidence, GscQueryRow[] Rows, string Source) Demand(RunSnapshot run, NeighborhoodArea area,
        IReadOnlyList<NeighborhoodArea> inventory, IReadOnlyList<(GscQueryRow Query, string Words)> queries)
    {
        if (!run.GscImported) return (false, "Unknown — no GSC import", [], "");
        var gsc = run.Gsc;
        var period = gsc is { StartDate.Length: > 0, EndDate.Length: > 0 }
            ? $"{gsc.StartDate} to {gsc.EndDate}" : "window unavailable";
        var evidence = new List<string>();
        var name = Words(area.Name);
        var rows = queries.Where(q => q.Words.Contains(name) && Matches(q.Words, area, inventory)
                && LocalIntent(q.Words, area))
            .Select(q => q.Query).ToArray();
        foreach (var scope in rows.GroupBy(r => r.Page.Length == 0))
        {
            var example = scope.OrderByDescending(r => r.Impressions).First();
            var label = scope.Key ? "Property only" : "Page attributed";
            evidence.Add($"{label} ({scope.Count()} rows): {scope.Sum(q => q.Impressions)} impressions, " +
                $"{scope.Sum(q => q.Clicks)} clicks. Top: {example.Query} {example.Page}".TrimEnd());
        }
        if (rows.Length == 0) evidence.Add("Unknown — no unambiguous local car wash query");
        var source = $"GSC {gsc?.Source} {period}. Saved rows only, incomplete demand.";
        evidence.Add(source);
        return (rows.Any(q => q.Impressions > 0 || q.Clicks > 0), string.Join("\n", evidence), rows, source);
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
            var distances = points.Select(s => (Site: s, Miles: Miles(area, s))).Where(d => d.Miles <= 5).ToArray();
            var selection = Select(distances);
            var automatic = area.Imported && selection.Candidates.Count > 0;
            return (area, automatic, selection, distances);
        }).Where(x => x.automatic || x.area.Manual || x.area.Selected).ToArray();

        var pages = run.Pages.ToDictionary(p => p.Url);
        var links = ResolveLinks(run, pages).ToLookup(e => e.From);
        var storeUrls = stores.Where(s => !s.Reason.Contains("Directory or multiple businesses"))
            .Select(s => s.Url).ToHashSet();
        var directories = run.Pages.Where(p => !storeUrls.Contains(p.Url) && !p.GscOnly && p.StatusCode == 200
            && p.Indexable && !p.CanonicalDiffers && (p.Canonical == "" || p.Canonical == p.Url)
            && p.Redirects.Count == 0 && (p.FinalUrl == "" || p.FinalUrl == p.Url)
            && NeighborhoodInputs.Internal(run, p.Url))
            .Select(p => (Page: p, Text: Words($"{p.Title} {p.H1}"))).ToArray();
        var queries = run.Queries.Where(q => q.Page == "" || NeighborhoodInputs.Internal(run, q.Page))
            .Select(q => (Query: q, Words: Words(q.Query))).Where(q => Wash(q.Words)).ToArray();
        var plans = new List<NeighborhoodPlan>();
        foreach (var (area, automatic, selection, distances) in areas)
        {
            var local = inputs.LocalEvidence.SingleOrDefault(e => e.AreaId == area.Id);
            var ids = selection.CandidateIds;
            var overlap = areas.Where(a => a.area != area)
                .Select(a => (a.area.Id, Count: ids.Intersect(a.selection.CandidateIds).Count()))
                .Where(o => o.Count > 0).ToDictionary(o => o.Id, o => o.Count);
            var nearby = distances.Where(d => d.Site.Eligible).Select(d => d.Site).ToArray();
            var urls = nearby.Select(s => s.Url).ToHashSet();
            var relevant = directories.Select(d => (d.Page, d.Text,
                Count: links[d.Page.Url].Where(e => urls.Contains(e.To)).Select(e => e.To).Distinct().Count()))
                .OrderByDescending(d => d.Count).ThenBy(d => d.Page.Url, StringComparer.Ordinal).ToArray();
            var parents = relevant.Where(d => Market(d.Text, area, inputs.Areas)
                && DirectoryHeading(d.Page)).ToArray();
            var parent = parents.FirstOrDefault(d => local == null || d.Page.Url == local.ParentUrl).Page;
            // An area-only guide can still serve this market when its links confirm the nearby stores.
            // If the market cannot be resolved, don't recommend creating a potentially duplicate page.
            var possible = relevant.Where(d => Mentions(d.Text, area.Name) && (Wash(d.Text) || d.Count > 0)
                && !inputs.Areas.Any(a => a != area && Words(a.Name) == Words(area.Name)
                    && Matches(d.Text, a, inputs.Areas))).ToArray();
            var guides = possible.Where(d => Matches(d.Text, area, inputs.Areas)
                    || (d.Count > 0 && !inputs.Areas.Any(a => a != area && Words(a.Name) == Words(area.Name))))
                .Select(d => d.Page);
            var titles = nearby.Where(s => pages.TryGetValue(s.Url, out var page)
                    && Mentions(Words(page.Title), area.Name)
                    && Market(Words($"{page.Title} {s.Address}"), area, inputs.Areas))
                .Select(s => pages[s.Url]);
            var coverage = guides.Concat(titles).DistinctBy(p => p.Url).ToArray();
            var sources = coverage.Select(p => p.Url).Append(parent?.Url ?? "").Where(s => s != "").Distinct();
            var recommendations = sources.DefaultIfEmpty("").SelectMany(source =>
                selection.Candidates.Select(d => Recommend(source, d.Site, links))).ToArray();
            var demand = Demand(run, area, inputs.Areas, queries);
            var missing = new List<string>();
            if (coverage.Length == 0 && possible.Length > 0)
                missing.Add($"check the market served by {possible[0].Page.Url}");
            if (area.CoordinateConflict) missing.Add("resolve conflicting reference points");
            if (ids.Count == 0) missing.Add("verify a suitable store within five miles");
            if (!demand.Positive) missing.Add("confirm positive local wash demand");
            if (parent == null) missing.Add("verify a relevant, indexable parent directory");
            if (local == null) missing.Add("document a verified local difference");
            if (ids.Count > 0 && overlap.Values.Contains(ids.Count)) missing.Add("distinguish the same store selection");
            var improve = coverage.Length > 0 && !area.CoordinateConflict && ids.Count > 0;
            var decision = improve ? "Improve" : missing.Count == 0 ? "Create" : "Defer";
            var reason = improve ? "Existing coverage names this area. Review the links and local details."
                : decision == "Create" ? "Local wash demand and a verified difference have no matching guide or store title."
                : "Before creating a guide, " + string.Join(" and ", missing) + ".";
            plans.Add(new(area, automatic, selection, parent?.Url ?? "", coverage.FirstOrDefault()?.Url ?? "",
                string.Join("\n", coverage.Select(p => $"{p.Title} — {p.Url}")), recommendations, overlap,
                decision, reason, demand.Evidence, local, demand.Rows, demand.Source));
        }
        return plans;
    }
}
