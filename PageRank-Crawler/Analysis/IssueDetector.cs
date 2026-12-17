using System.Text.RegularExpressions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public static class IssueDetector
{
    public static List<Issue> Detect(
        RunSnapshot snapshot,
        IReadOnlyCollection<string> keywords,
        CrawlConfig config)
    {
        var issues = new List<Issue>();
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var inbound = snapshot.Pages.ToDictionary(page => page.Url, page => page.InboundLinks, StringComparer.Ordinal);

        foreach (var page in snapshot.Pages)
        {
            var linksIn = inbound.GetValueOrDefault(page.Url);
            if (!page.RobotsAllowed && linksIn > 0)
                issues.Add(New("robots-blocked-but-linked", page.Url, $"{linksIn} internal links point at a URL blocked by robots.txt"));

            if (page.StatusCode >= 400 && linksIn > 0)
                issues.Add(New("error-with-inbound-links", page.Url, $"HTTP {page.StatusCode} with {linksIn} internal links"));

            if (page.StatusCode == 0 && page.RobotsAllowed && linksIn > 0)
                issues.Add(New("not-fetched", page.Url, "Linked URL was not fetched"));

            if (page.Redirects.Count > 1)
                issues.Add(New("redirect-chain", page.Url, $"{page.Redirects.Count} hops to {page.FinalUrl}"));

            if (IsLoop(page.Redirects))
                issues.Add(New("redirect-loop", page.Url, "Redirect chain visits the same URL twice"));

            if (page.Canonical.Length > 0 && !page.Canonical.Equals(page.Url, StringComparison.Ordinal))
                issues.Add(New("canonical-points-elsewhere", page.Url, page.Canonical));

            if (linksIn > 0 && (PageExtractor.HasDirective(page.MetaRobots, "noindex") || PageExtractor.HasDirective(page.XRobotsTag, "noindex")))
                issues.Add(New("noindex-with-inbound-links", page.Url, $"{linksIn} internal links point at a noindex URL"));

            if (RenderedOnlyContent(page))
                issues.Add(New("rendered-only-content", page.Url, $"Raw words {page.RawWordCount}, rendered words {page.WordCount}"));

            if (page.RenderedOnlyLinks > 0)
                issues.Add(New("rendered-only-links", page.Url, page.RenderedOnlyLinkSample));

            if (page.Indexable && page.Title.Length == 0)
                issues.Add(New("missing-title", page.Url, "Indexable page has no title"));

            if (page.Indexable && page.H1.Length == 0)
                issues.Add(New("missing-h1", page.Url, "Indexable page has no H1"));

            if (page.Indexable && page.MetaDescription.Length == 0)
                issues.Add(New("missing-meta-description", page.Url, "Indexable page has no meta description"));

            if (page.InSitemap && !page.Url.Equals(snapshot.StartUrl, StringComparison.Ordinal) && linksIn == 0)
                issues.Add(New("orphan-page", page.Url, "In the sitemap with no followed internal links"));
        }

        issues.AddRange(DuplicateField(snapshot.Pages.Where(page => page.Indexable && page.Title.Length > 0), page => page.Title, "duplicate-title", "Title"));
        issues.AddRange(DuplicateField(snapshot.Pages.Where(page => page.Indexable && page.H1.Length > 0), page => page.H1, "duplicate-h1", "H1"));

        foreach (var pattern in snapshot.Patterns.Where(pattern => pattern.Discovered >= config.CrawlTrapThreshold))
            issues.Add(New("crawl-trap", pattern.Pattern, $"{pattern.Discovered} URLs discovered, {pattern.Crawled} crawled"));

        foreach (var duplicate in snapshot.Duplicates)
            issues.Add(New("near-duplicate", duplicate.Url, $"Distance {duplicate.Distance} from {duplicate.OtherUrl}"));

        issues.AddRange(KeywordIssues(snapshot, keywords));
        issues.AddRange(StructuredDataIssues(snapshot, config));
        return issues;
    }

    internal static bool RenderedOnlyContent(SnapshotPage page) =>
        page.StatusCode == 200 && (page.WordCount - page.RawWordCount > 50 && page.WordCount > page.RawWordCount * 1.5
            || page.RawWordCount < 20 && page.WordCount > 80);

    public static void RefreshRankIssues(RunSnapshot snapshot, IReadOnlyCollection<string> keywords)
    {
        snapshot.Issues.RemoveAll(issue => issue.Code == "keyword-on-low-pagerank-page");
        snapshot.Issues.AddRange(LowRankKeywordIssues(snapshot, keywords));
        IssuePrioritizer.Apply(snapshot);
    }

    internal static IEnumerable<string> CompetingPages(IEnumerable<KeywordHit> hits,
        IReadOnlyDictionary<string, SnapshotPage> pages) =>
        hits.Where(hit => (hit.TitleHits > 0 || hit.H1Hits > 0) &&
                pages.GetValueOrDefault(hit.Url) is { Indexable: true, GscOnly: false })
            .Select(hit => hit.Url).Distinct(StringComparer.Ordinal);

    private static IEnumerable<Issue> KeywordIssues(RunSnapshot snapshot, IReadOnlyCollection<string> keywords)
    {
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var byKeyword = snapshot.KeywordHits.GroupBy(hit => hit.Keyword, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        foreach (var group in byKeyword)
        {
            var competing = CompetingPages(group.Value, pages).ToList();
            if (competing.Count < 2)
                continue;

            var best = BestPage(group.Value, pages);
            yield return New("keyword-cannibalization", best?.Url ?? competing[0], $"{group.Key} is targeted by {string.Join(", ", competing.Take(5))}");
        }

        var targeted = new HashSet<string>(byKeyword.Where(group => group.Value.Any(hit => pages.TryGetValue(hit.Url, out var page) && page.Indexable && (hit.TitleHits > 0 || hit.H1Hits > 0 || hit.UrlHits > 0))).Select(group => group.Key), StringComparer.Ordinal);
        foreach (var keyword in keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).Distinct())
        {
            if (!targeted.Contains(keyword))
                yield return New("keyword-without-page", "", $"No indexable title, H1, or URL targets \"{keyword}\"");
        }

        foreach (var issue in LowRankKeywordIssues(snapshot, keywords))
            yield return issue;
    }

    private static IEnumerable<Issue> LowRankKeywordIssues(RunSnapshot snapshot, IReadOnlyCollection<string> keywords)
    {
        var indexable = snapshot.Pages.Where(page => page.HasIndexablePageRank).Select(page => page.IndexablePageRank).OrderBy(score => score).ToList();
        if (indexable.Count < 4)
            yield break;

        var median = indexable.Count % 2 == 1
            ? indexable[indexable.Count / 2]
            : (indexable[indexable.Count / 2 - 1] + indexable[indexable.Count / 2]) / 2;
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var interesting = keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).ToHashSet(StringComparer.Ordinal);

        foreach (var group in snapshot.KeywordHits.GroupBy(hit => hit.Keyword, StringComparer.Ordinal))
        {
            if (!interesting.Contains(group.Key))
                continue;

            var bestHit = group.Where(hit => pages.TryGetValue(hit.Url, out var page) && page.Indexable && (hit.TitleHits > 0 || hit.H1Hits > 0))
                .OrderByDescending(hit => hit.Score)
                .ThenByDescending(hit => pages[hit.Url].IndexablePageRank)
                .FirstOrDefault();
            if (bestHit == null)
                continue;

            var best = pages[bestHit.Url];
            if (best.HasIndexablePageRank && best.IndexablePageRank < median)
                yield return New("keyword-on-low-pagerank-page", best.Url, $"\"{group.Key}\" is targeted here, below the median indexable PageRank");
        }
    }

    private static IEnumerable<Issue> StructuredDataIssues(RunSnapshot snapshot, CrawlConfig config)
    {
        foreach (var expectation in config.StructuredDataExpectations)
        {
            if (string.IsNullOrWhiteSpace(expectation.UrlPattern) || expectation.RequiredTypes.Count == 0)
                continue;

            Regex regex;
            try
            {
                regex = new Regex(expectation.UrlPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                continue;
            }

            foreach (var page in snapshot.Pages.Where(page => page.Indexable && regex.IsMatch(page.Url)))
            {
                var present = page.JsonLdTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = expectation.RequiredTypes.Where(type => !present.Contains(type)).ToList();
                if (missing.Count > 0)
                    yield return New("missing-structured-data", page.Url, "Missing " + string.Join(", ", missing));
            }
        }
    }

    private static SnapshotPage? BestPage(IEnumerable<KeywordHit> hits, Dictionary<string, SnapshotPage> pages)
    {
        return hits
            .Where(hit => pages.ContainsKey(hit.Url))
            .OrderByDescending(hit => hit.Score)
            .ThenByDescending(hit => pages[hit.Url].IndexablePageRank)
            .Select(hit => pages[hit.Url])
            .FirstOrDefault();
    }

    private static IEnumerable<Issue> DuplicateField(IEnumerable<SnapshotPage> pages, Func<SnapshotPage, string> field, string code, string label)
    {
        foreach (var group in pages.GroupBy(page => field(page).Trim(), StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            var urls = group.Select(page => page.Url).ToList();
            foreach (var url in urls)
                yield return New(code, url, $"{label} \"{group.Key}\" is also on {string.Join(", ", urls.Where(other => other != url).Take(3))}");
        }
    }

    private static bool IsLoop(IReadOnlyList<RedirectHop> hops)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hop in hops)
        {
            if (!seen.Add(hop.From) || hop.From.Equals(hop.To, StringComparison.Ordinal))
                return true;
        }

        return hops.Count > 0 && seen.Contains(hops[^1].To) && hops.Any(hop => hop.To.Equals(hops[0].From, StringComparison.Ordinal));
    }

    private static Issue New(string code, string url, string detail) => new() { Code = code, Url = url, Detail = detail };
}

public static class IssuePrioritizer
{
    public static void Apply(RunSnapshot snapshot)
    {
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        foreach (var issue in snapshot.Issues)
        {
            pages.TryGetValue(issue.Url, out var page);
            var rank = page == null ? 0 : Math.Max(page.PageRank, page.IndexablePageRank);
            var impressions = page?.Impressions ?? 0;
            issue.Priority = Math.Round((rank + 0.000001) * (1 + Math.Log10(impressions + 1)), 6);
        }

        snapshot.Issues = snapshot.Issues
            .OrderByDescending(issue => issue.Priority)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ThenBy(issue => issue.Url, StringComparer.Ordinal)
            .ToList();
    }
}
