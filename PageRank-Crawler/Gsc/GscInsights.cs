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
    public string Url { get; set; } = "";

    public string CoverageState { get; set; } = "";

    public string Verdict { get; set; } = "";

    public string GoogleCanonical { get; set; } = "";

    public string LastCrawlTime { get; set; } = "";
}

public sealed class GscImport
{
    public List<GscPageMetric> Pages { get; set; } = [];

    public List<GscQueryRow> Queries { get; set; } = [];

    public List<GscInspection> Inspections { get; set; } = [];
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

    public static void Apply(RunSnapshot snapshot, GscImport import, GscConfig config, UrlNormalizer normalizer, IReadOnlyCollection<string> keywords)
    {
        var known = snapshot.Pages.Select(page => page.Url).ToHashSet(StringComparer.Ordinal);
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);

        foreach (var metric in import.Pages)
        {
            var url = normalizer.Normalize(metric.Url) ?? metric.Url;
            if (!pages.TryGetValue(url, out var page))
            {
                page = new SnapshotPage { Url = url, FinalUrl = url, IndexableReason = "not-crawled", RobotsAllowed = true };
                snapshot.Pages.Add(page);
                pages[url] = page;
            }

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
            page.GoogleCanonical = inspection.GoogleCanonical;
            page.LastCrawlTime = inspection.LastCrawlTime;
        }

        foreach (var query in import.Queries)
            query.Page = normalizer.Normalize(query.Page) ?? query.Page;

        snapshot.Queries = import.Queries;
        snapshot.GscImported = true;
        snapshot.Issues.RemoveAll(issue => Codes.Contains(issue.Code, StringComparer.Ordinal));
        snapshot.Issues.AddRange(Build(snapshot, config, normalizer, keywords, known));
        Analysis.IssuePrioritizer.Apply(snapshot);
    }

    private static IEnumerable<Issue> Build(RunSnapshot snapshot, GscConfig config, UrlNormalizer normalizer, IReadOnlyCollection<string> keywords, HashSet<string> crawled)
    {
        var indexableRanks = snapshot.Pages.Where(page => page.Indexable).Select(page => page.IndexablePageRank).OrderBy(score => score).ToList();
        var highRank = indexableRanks.Count == 0 ? double.MaxValue : indexableRanks[Math.Clamp((int)Math.Ceiling(indexableRanks.Count * 0.8) - 1, 0, indexableRanks.Count - 1)];
        foreach (var page in snapshot.Pages.Where(page => page.Indexable && page.IndexablePageRank >= highRank && page.Impressions < config.LowImpressionThreshold))
            yield return new Issue { Code = "high-pagerank-low-impressions", Url = page.Url, Detail = $"Indexable PageRank {page.IndexablePageRank:0.0000} with {page.Impressions:0} impressions" };

        var keywordSet = keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).ToHashSet(StringComparer.Ordinal);
        foreach (var query in snapshot.Queries.Where(query => query.Position is >= 8 and <= 20 && query.Impressions >= config.StrikingDistanceMinImpressions))
            yield return new Issue { Code = "striking-distance", Url = query.Page, Detail = $"\"{query.Query}\" averages position {query.Position:0.0} with {query.Impressions:0} impressions" };

        foreach (var query in snapshot.Queries.Where(query => query.Impressions >= config.MissingKeywordMinImpressions && !keywordSet.Contains(query.Query.Trim().ToLowerInvariant())))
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
            yield return new Issue { Code = "gsc-page-not-crawled", Url = page.Url, Detail = $"{page.Impressions:0} impressions on a URL the crawl did not reach" };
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
