using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Gsc;

public sealed class GscPageMetric
{
    public string Url { get; set; } = "";

    public double Clicks { get; set; }

    public double Impressions { get; set; }

    public double Ctr { get; set; }

    public double Position { get; set; }
}

public sealed class GscInspection
{
    public DateTimeOffset? InspectedAt { get; set; }
    public string? CrawledAs { get; set; }
    public string? PageFetchState { get; set; }

    public string Url { get; set; } = "";

    public string CoverageState { get; set; } = "";

    public string Verdict { get; set; } = "";

    public string GoogleCanonical { get; set; } = "";

    public string LastCrawlTime { get; set; } = "";
}

public sealed class GscImport
{
    public GscCsvExport? Csv { get; set; }
    public List<Visibility.SearchSlice> VisibilitySlices { get; set; } = [];
    public List<SearchBreakdown> Breakdowns { get; set; } = [];

    public List<GscPageMetric> Pages { get; set; } = [];

    public List<GscQueryRow> Queries { get; set; } = [];

    // API-only. Property rows have no page. Never sum paired page impressions to estimate these.
    public List<GscQueryRow> PropertyQueries { get; set; } = [];
    public List<GscQueryRow> PreviousPropertyQueries { get; set; } = [];
    public List<GscQueryRow> PreviousQueries { get; set; } = [];

    public List<GscInspection> Inspections { get; set; } = [];

    public string Source { get; set; } = "";

    public string StartDate { get; set; } = "";

    public string EndDate { get; set; } = "";

    public string PreviousStartDate { get; set; } = "";
    public string PreviousEndDate { get; set; } = "";
    public List<string> QueryWarnings { get; set; } = [];

    /// <summary>Property-wide totals when the source reports them. Page rows do not add up to these.</summary>
    public double TotalClicks { get; set; }

    public double TotalImpressions { get; set; }
}

public static class GscInsights
{
    private static readonly string[] Codes =
    [
        "high-pagerank-low-impressions",
        "striking-distance",
        "indexable-not-indexed",
        "google-canonical-mismatch",
        "query-missing-from-keywords",
        "gsc-page-not-crawled"
    ];

    /// <summary>
    /// Drops rows for hosts the crawl did not cover (a domain property reports every subdomain)
    /// and describes what was kept and what was left out.
    /// </summary>
    public static GscSummary KeepCrawledHosts(GscImport import, UrlNormalizer normalizer)
    {
        var summary = new GscSummary
        {
            PropertyTotalsObserved = import.Breakdowns.Any(b => b.Page == null && b.Dimension == "date") || import.TotalImpressions > 0 || import.TotalClicks > 0,
            Source = import.Source,
            Csv = import.Csv,
            StartDate = import.StartDate,
            EndDate = import.EndDate,
            PreviousStartDate = import.PreviousStartDate,
            PreviousEndDate = import.PreviousEndDate,
            QueryWarnings = import.QueryWarnings,
            Clicks = import.TotalClicks,
            Impressions = import.TotalImpressions,
            HasInspections = import.Inspections.Count > 0,
            QueriesHavePages = import.Queries.Any(query => query.Page.Length > 0)
        };

        var other = import.Pages.Where(page => !normalizer.IsInternal(page.Url)).ToList();
        summary.OtherHosts = other
            .GroupBy(page => Uri.TryCreate(page.Url, UriKind.Absolute, out var uri) ? uri.Host : page.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => new GscHostTotal
            {
                Host = group.Key,
                Urls = group.Count(),
                Clicks = group.Sum(page => page.Clicks),
                Impressions = group.Sum(page => page.Impressions)
            })
            .OrderByDescending(host => host.Clicks)
            .ToList();

        import.Pages.RemoveAll(page => !normalizer.IsInternal(page.Url));
        import.Queries.RemoveAll(query => query.Page.Length > 0 && !normalizer.IsInternal(query.Page));
        import.PreviousQueries.RemoveAll(query => !normalizer.IsInternal(query.Page));
        import.Breakdowns.RemoveAll(row => row.Page is { Length: > 0 } url && !normalizer.IsInternal(url));
        import.VisibilitySlices = import.VisibilitySlices
            .Where(slice => normalizer.IsInternal(slice.Page))
            .Select(slice => slice with { Page = normalizer.Normalize(slice.Page) ?? slice.Page })
            .ToList();
        summary.PageRows = import.Pages.Count;
        summary.QueryRows = import.Queries.Count;
        return summary;
    }

    public static void Apply(RunSnapshot snapshot, GscImport import, GscConfig config, UrlNormalizer normalizer, IReadOnlyCollection<string> keywords)
    {
        // A second import replaces the first instead of adding to it.
        snapshot.Pages.RemoveAll(page => page.GscOnly);
        foreach (var page in snapshot.Pages)
        {
            page.InspectedAt = null;
            page.GoogleCrawledAs = null;
            page.GooglePageFetchState = null;
            page.HasSearchPerformanceRow = null;
            page.LastObservedImpressionDate = null;
            page.Clicks = 0;
            page.Impressions = 0;
            page.Ctr = 0;
            page.AvgPosition = 0;
            page.CoverageState = "";
            page.IndexVerdict = "";
            page.GoogleCanonical = "";
            page.LastCrawlTime = "";
        }

        var known = snapshot.Pages.Select(page => page.Url).ToHashSet(StringComparer.Ordinal);
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);

        foreach (var metric in import.Pages)
        {
            var url = normalizer.Normalize(metric.Url) ?? metric.Url;
            if (!pages.TryGetValue(url, out var page))
            {
                page = new SnapshotPage { Url = url, FinalUrl = url, IndexableReason = "not-crawled", RobotsAllowed = true, GscOnly = true };
                snapshot.Pages.Add(page);
                pages[url] = page;
            }

            page.HasSearchPerformanceRow = true;
            page.Clicks += metric.Clicks;
            page.Impressions += metric.Impressions;
            page.Ctr = page.Impressions == 0 ? 0 : page.Clicks / page.Impressions;
            page.AvgPosition = metric.Position;
        }

        foreach (var inspection in import.Inspections)
        {
            var url = normalizer.Normalize(inspection.Url) ?? inspection.Url;
            if (!pages.TryGetValue(url, out var page))
                continue;

            page.CoverageState = inspection.CoverageState;
            page.IndexVerdict = inspection.Verdict;
            page.InspectedAt = inspection.InspectedAt;
            page.GoogleCrawledAs = inspection.CrawledAs;
            page.GooglePageFetchState = inspection.PageFetchState;
            page.GoogleCanonical = inspection.GoogleCanonical;
            page.LastCrawlTime = inspection.LastCrawlTime;
        }

        foreach (var query in import.Queries.Concat(import.PreviousQueries))
            query.Page = normalizer.Normalize(query.Page) ?? query.Page;

        snapshot.SearchBreakdowns = import.Breakdowns;
        foreach (var row in import.Breakdowns.Where(r => r.SearchType == "web" && r.Dimension == "date" && r.Page != null && r.Impressions > 0))
        {
            var url = normalizer.Normalize(row.Page!) ?? row.Page!;
            if (pages.TryGetValue(url, out var page) && string.CompareOrdinal(page.LastObservedImpressionDate, row.Key) < 0)
                page.LastObservedImpressionDate = row.Key;
        }
        snapshot.Queries = import.Queries;
        snapshot.PreviousQueries = import.PreviousQueries;
        snapshot.PropertyQueries = import.PropertyQueries;
        snapshot.PreviousPropertyQueries = import.PreviousPropertyQueries;
        Analysis.SearchCoverage.Update(snapshot);
        snapshot.GscImported = true;
        snapshot.Issues.RemoveAll(issue => Codes.Contains(issue.Code, StringComparer.Ordinal));
        snapshot.Issues.AddRange(Build(snapshot, config, normalizer, keywords, known));
        Analysis.IssuePrioritizer.Apply(snapshot);
    }

    private static IEnumerable<Issue> Build(RunSnapshot snapshot, GscConfig config, UrlNormalizer normalizer, IReadOnlyCollection<string> keywords, HashSet<string> crawled)
    {
        var indexableRanks = snapshot.Pages.Where(page => page.HasIndexablePageRank).Select(page => page.IndexablePageRank).OrderBy(score => score).ToList();
        var highRank = indexableRanks.Count == 0 ? double.MaxValue : indexableRanks[Math.Clamp((int)Math.Ceiling(indexableRanks.Count * 0.8) - 1, 0, indexableRanks.Count - 1)];
        foreach (var page in snapshot.Pages.Where(page => page.HasIndexablePageRank && page.HasSearchPerformanceRow == true &&
            page.IndexablePageRank >= highRank && page.Impressions < config.LowImpressionThreshold))
            yield return new Issue { Code = "high-pagerank-low-impressions", Url = page.Url, Detail = $"Indexable PageRank {page.IndexablePageRank:0.0000} with {page.Impressions:0} impressions" };

        var keywordSet = keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).ToHashSet(StringComparer.Ordinal);
        // Largest first: rows without a page all get the same priority, and the sort that follows is stable.
        foreach (var query in snapshot.Queries.Where(query => query.Position is > 1 and <= 20 && query.Impressions >= config.StrikingDistanceMinImpressions).OrderByDescending(query => query.Impressions))
            yield return new Issue { Code = "striking-distance", Url = query.Page, Detail = $"\"{query.Query}\" averages position {query.Position:0.0} with {query.Impressions:0} impressions" };

        foreach (var query in snapshot.Queries.Where(query => query.Impressions >= config.MissingKeywordMinImpressions && !keywordSet.Contains(query.Query.Trim().ToLowerInvariant())).OrderByDescending(query => query.Impressions))
            yield return new Issue { Code = "query-missing-from-keywords", Url = query.Page, Detail = $"\"{query.Query}\" has {query.Impressions:0} impressions and is not in keywords.txt" };

        foreach (var page in snapshot.Pages.Where(page => page.Indexable && IsNotIndexed(page)))
            yield return new Issue { Code = "indexable-not-indexed", Url = page.Url, Detail = string.IsNullOrWhiteSpace(page.CoverageState) ? page.IndexVerdict : page.CoverageState };

        foreach (var page in snapshot.Pages.Where(page => page.GoogleCanonical.Length > 0))
        {
            var google = normalizer.Normalize(page.GoogleCanonical) ?? page.GoogleCanonical;
            var ours = page.Canonical.Length > 0 ? page.Canonical : page.Url;
            if (!google.Equals(ours, StringComparison.OrdinalIgnoreCase))
                yield return new Issue { Code = "google-canonical-mismatch", Url = page.Url, Detail = $"Google chose {google}; the page declares {ours}" };
        }

        foreach (var page in snapshot.Pages.Where(page => page.Impressions > 0 && !crawled.Contains(page.Url)))
            yield return new Issue { Code = "gsc-page-not-crawled", Url = page.Url, Detail = DescribeUnreached(page) };
    }

    /// <summary>The detail for a URL Google shows and the crawl did not reach, with its live status once that has been checked.</summary>
    public static string DescribeUnreached(SnapshotPage page)
    {
        var seen = $"{page.Clicks:0} clicks and {page.Impressions:0} impressions on a URL the crawl did not reach.";
        return page.StatusCode switch
        {
            0 => seen,
            >= 300 and < 400 => $"{seen} It redirects ({page.StatusCode}) to {page.FinalUrl}",
            >= 400 => $"{seen} It returns {page.StatusCode}.",
            _ => $"{seen} It returns {page.StatusCode}, and no crawled page links to it."
        };
    }

    private static bool IsNotIndexed(SnapshotPage page)
    {
        if (page.IndexVerdict.Length == 0 && page.CoverageState.Length == 0)
            return false;

        if (page.IndexVerdict.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
            return true;

        return page.CoverageState.Contains("not indexed", StringComparison.OrdinalIgnoreCase)
            || page.CoverageState.Contains("excluded", StringComparison.OrdinalIgnoreCase);
    }
}
