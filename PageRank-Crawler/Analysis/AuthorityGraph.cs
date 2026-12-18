using System.Globalization;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record AuthorityScope(string Url, bool Included, string Reason, string HtmlEvidence);
internal sealed record AuthorityEdge(string From, string To, string Region, int TemplateSources,
    double PlacementWeight, double DiscountedWeight, bool EstimatedPlacement, long Occurrences,
    string RecordedTarget, string Anchor)
{
    public double MainWeight => Region == "main" ? 1 : 0;
    public bool Template => Region is "nav" or "header" or "footer";
}

internal sealed record AuthorityScore(double Share, double Rank);
internal sealed record PageAuthority(string Url, AuthorityScore Equal, AuthorityScore Placement,
    AuthorityScore Discounted, AuthorityScore Main, int Sources, int MainSources, int NavSources,
    int HeaderSources, int FooterSources, int OtherSources, int EstimatedSources)
{
    public int TemplateSources => NavSources + HeaderSources + FooterSources;
    public double? TemplateFraction => Sources == 0 ? null : (double)TemplateSources / Sources;
    public double RankSpread => Math.Max(Math.Max(Equal.Rank, Placement.Rank), Math.Max(Discounted.Rank, Main.Rank))
        - Math.Min(Math.Min(Equal.Rank, Placement.Rank), Math.Min(Discounted.Rank, Main.Rank));
}

internal sealed record AuthorityGraph(Uri Site, bool Preview, List<AuthorityScope> Scope,
    List<AuthorityEdge> Edges, List<PageAuthority> Pages, int FollowedRows)
{
    internal static AuthorityGraph Build(RunSnapshot run, CancellationToken token = default)
    {
        if (!Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var site) || site.Scheme is not ("https" or "http")
            || site.UserInfo.Length > 0 || run.Host.Length > 0 && !site.Host.Equals(run.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A consistent HTTP(S) snapshot start URL and host are required.");

        var all = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var candidates = run.Pages.OrderBy(p => p.Url, StringComparer.Ordinal)
            .Select(p => (Page: p, Html: HtmlEvidence(p, run.EvidenceVersion == null)))
            .Select(x => (x.Page, x.Html, Reason: Exclusion(x.Page, site, x.Html))).ToList();
        var eligible = candidates.Where(x => x.Reason == null).ToList();
        var preview = eligible.Count > 0 && eligible.All(x => NoIndex(x.Page));
        var scope = new List<AuthorityScope>();
        var nodes = new Dictionary<string, SnapshotPage>(StringComparer.Ordinal);
        foreach (var (page, html, reason) in candidates)
        {
            var included = reason == null && (preview || page.Indexable && !NoIndex(page)
                && (page.Canonical.Length == 0 || page.Canonical == page.Url));
            scope.Add(new(page.Url, included, reason ?? (included ? preview ? "Noindex preview" : "Indexable"
                : "Not indexable or canonicalized"), html));
            if (included) nodes.Add(page.Url, page);
        }

        // Fold a recorded redirect or canonical only after checking the original target belongs to this site.
        var pairs = new Dictionary<(string From, string To), List<SnapshotLink>>();
        var followedRows = 0;
        foreach (var link in run.Links)
        {
            token.ThrowIfCancellationRequested();
            if (link.External || link.Nofollow || !nodes.TryGetValue(link.From, out var source)
                || Directive(source, "nofollow") || !all.TryGetValue(link.To, out var target))
                continue;

            var to = link.To;
            if (!preview && !nodes.ContainsKey(to) && SameOrigin(site, to) && !target.GscOnly
                && target.RobotsAllowed && (target.StatusCode is >= 300 and < 400
                    || target.StatusCode == 200 && !NoIndex(target) && target.Canonical.Length > 0))
                to = target.IndexableTarget;
            if (link.From == to || !nodes.ContainsKey(to)) continue;

            if (!pairs.TryGetValue((link.From, to), out var rows))
                pairs[(link.From, to)] = rows = [];
            rows.Add(link);
            followedRows++;
        }

        var winners = pairs.Select(pair =>
        {
            var best = pair.Value.OrderByDescending(x => PageExtractor.RegionWeight(x.Region))
                .ThenBy(x => x.To, StringComparer.Ordinal).ThenBy(x => x.AnchorText, StringComparer.Ordinal)
                .ThenBy(x => x.Region, StringComparer.Ordinal).ThenBy(x => x.Count).First();
            var region = best.Region is "main" or "nav" or "header" or "footer" or "other" ? best.Region : "unknown";
            return new AuthorityEdge(pair.Key.From, pair.Key.To, region, 0, PageExtractor.RegionWeight(region),
                0, region == "unknown" || best.Count != 1, pair.Value.Sum(x => (long)x.Count), best.To, best.AnchorText);
        }).OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal).ToList();

        // Winners already have exactly one row per source and resolved destination.
        var counts = winners.Where(e => e.Template).CountBy(e => e.To, StringComparer.Ordinal).ToDictionary();
        var edges = winners.Select(e =>
        {
            var count = e.Template ? counts[e.To] : 0;
            return e with
            {
                TemplateSources = count,
                DiscountedWeight = e.PlacementWeight / Math.Sqrt(Math.Max(1, count))
            };
        }).ToList();

        var urls = nodes.Keys.Order(StringComparer.Ordinal).ToList();
        Dictionary<string, AuthorityScore> Scores(Func<AuthorityEdge, double> weight)
        {
            token.ThrowIfCancellationRequested();
            var values = PageRankMath.Compute(urls, edges.Select(e => (e.From, e.To, weight(e))).ToList(),
                iterations: 20, damping: 0.85);
            var sum = values.Values.Sum();
            var scores = RankShares(urls.Select(u => values[u] / sum).ToArray());
            return urls.Select((url, i) => (url, score: scores[i]))
                .ToDictionary(x => x.url, x => x.score, StringComparer.Ordinal);
        }

        var equal = Scores(_ => 1);
        var placement = Scores(e => e.PlacementWeight);
        var discounted = Scores(e => e.DiscountedWeight);
        var main = Scores(e => e.MainWeight);
        var inbound = edges.ToLookup(e => e.To, StringComparer.Ordinal);
        var pages = urls.Select(url =>
        {
            var links = inbound[url];
            int Count(string region) => links.Count(e => e.Region == region);
            return new PageAuthority(url, equal[url], placement[url], discounted[url], main[url], links.Count(),
                Count("main"), Count("nav"), Count("header"), Count("footer"), Count("other") + Count("unknown"),
                links.Count(e => e.EstimatedPlacement));
        }).ToList();
        return new(site, preview, scope, edges, pages, followedRows);
    }

    internal static AuthorityScore[] RankShares(double[] shares)
    {
        // A fixed number of significant digits keeps ties transitive at every graph scale.
        // Round only model rank keys. Keep original shares and observed metric values intact.
        var culture = CultureInfo.InvariantCulture;
        var ranks = MidRanks(shares.Select(share => -double.Parse(share.ToString("G12", culture), culture)).ToArray());
        return shares.Select((share, i) => new AuthorityScore(share, ranks[i])).ToArray();
    }

    internal static double[] MidRanks(double[] values)
    {
        var order = Enumerable.Range(0, values.Length).OrderBy(i => values[i]).ToArray();
        var ranks = new double[values.Length];
        for (var i = 0; i < values.Length;)
        {
            var end = i + 1;
            while (end < values.Length && values[order[i]] == values[order[end]]) end++;
            var rank = (i + 1d + end) / 2;
            while (i < end) ranks[order[i++]] = rank;
        }
        return ranks;
    }

    internal static bool SameOrigin(Uri site, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == site.Scheme && uri.Host == site.Host
        && uri.Port == site.Port && uri.UserInfo.Length == 0;

    private static bool Directive(SnapshotPage page, string directive) =>
        PageExtractor.HasDirective(page.MetaRobots, directive) || PageExtractor.HasDirective(page.XRobotsTag, directive);

    private static bool NoIndex(SnapshotPage page) =>
        page.IndexableReason == "noindex" || Directive(page, "noindex");

    private static string? Exclusion(SnapshotPage p, Uri site, string html)
    {
        if (!SameOrigin(site, p.Url) || p.FinalUrl.Length > 0 && !SameOrigin(site, p.FinalUrl)) return "Outside origin";
        if (p.GscOnly) return "GSC only";
        if (!p.RobotsAllowed) return "Robots blocked";
        if (!string.IsNullOrWhiteSpace(p.Error)) return "Capture error";
        if (p.StatusCode != 200) return $"HTTP {p.StatusCode}";
        return html is "Non-HTML" or "Unknown" ? html : null;
    }

    private static string HtmlEvidence(SnapshotPage page, bool legacy)
    {
        var mime = page.Http?.MediaType?.Split(';')[0].Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(mime))
            return mime is "text/html" or "application/xhtml+xml" ? mime : "Non-HTML";
        if (page.Document != null) return "Assumed from document";
        return legacy && (page.Title.Length > 0 || page.MetaDescription.Length > 0)
            ? "Assumed from legacy metadata" : "Unknown";
    }
}
