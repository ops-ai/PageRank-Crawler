using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class AnalysisTests
{
    [Fact]
    public void Classifies_indexability_and_folds_rank_through_redirects_and_canonicals()
    {
        var home = Page("https://example.com/", text: "home book shop", links:
        [
            Link("https://example.com/", "https://example.com/old", "main"),
            Link("https://example.com/", "https://example.com/canonical", "main"),
            Link("https://example.com/", "https://example.com/noindex", "nofollow", "footer")
        ]);
        var old = Page("https://example.com/old", status: 301, finalUrl: "https://example.com/target");
        old.Redirects =
        [
            new RedirectHop { From = "https://example.com/old", To = "https://example.com/mid", StatusCode = 301 },
            new RedirectHop { From = "https://example.com/mid", To = "https://example.com/target", StatusCode = 301 }
        ];
        var mid = Page("https://example.com/mid", status: 301, finalUrl: "https://example.com/target");
        var target = Page("https://example.com/target", title: "Book shop", h1: "Book shop", text: "The best book shop");
        var canonical = Page("https://example.com/canonical", title: "Book shop", canonical: "https://example.com/target");
        var noindex = Page("https://example.com/noindex", metaRobots: "noindex");
        var blocked = Page("https://example.com/secret", status: 0, robotsAllowed: false);
        blocked.Links = [];
        home.Links.Add(Link("https://example.com/", "https://example.com/secret", "main"));

        var other = Page("https://example.com/other", title: "Book shop", h1: "Book shop");
        home.Links.Add(Link("https://example.com/", "https://example.com/other", "main"));

        var snapshot = Analyze([home, old, mid, target, canonical, noindex, blocked, other], ["book shop"], new CrawlConfig
        {
            CrawlTrapThreshold = 2,
            StructuredDataExpectations = [new StructuredDataExpectation { UrlPattern = "/target", RequiredTypes = ["LocalBusiness"] }]
        });
        snapshot.Patterns = [new PatternStat { Pattern = "/filter?color", Discovered = 5, Crawled = 2 }];
        snapshot.Issues = IssueDetector.Detect(snapshot, ["book shop"], new CrawlConfig
        {
            CrawlTrapThreshold = 2,
            StructuredDataExpectations = [new StructuredDataExpectation { UrlPattern = "/target", RequiredTypes = ["LocalBusiness"] }]
        });

        Assert.Equal("indexable", PageOf(snapshot, "/target").IndexableReason);
        Assert.Equal("canonicalized", PageOf(snapshot, "/canonical").IndexableReason);
        Assert.Equal("noindex", PageOf(snapshot, "/noindex").IndexableReason);
        Assert.Equal("redirect", PageOf(snapshot, "/old").IndexableReason);
        Assert.Equal("https://example.com/target", PageOf(snapshot, "/old").IndexableTarget);
        Assert.True(PageOf(snapshot, "/target").IndexablePageRank > PageOf(snapshot, "/noindex").IndexablePageRank);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "redirect-chain" && issue.Url.EndsWith("/old"));
        Assert.Contains(snapshot.Issues, issue => issue.Code == "robots-blocked-but-linked");
        Assert.Contains(snapshot.Issues, issue => issue.Code == "canonical-points-elsewhere");
        Assert.Contains(snapshot.Issues, issue => issue.Code == "keyword-cannibalization");
        Assert.Contains(snapshot.Issues, issue => issue.Code == "missing-structured-data" && issue.Url.EndsWith("/target"));
        Assert.Contains(snapshot.Issues, issue => issue.Code == "crawl-trap");
        Assert.Contains(snapshot.Suggestions, suggestion => suggestion.Keyword == "book shop" && suggestion.ToUrl.EndsWith("/target"));
    }

    [Fact]
    public void Click_depth_starts_at_the_page_a_redirect_lands_on()
    {
        var start = Page("https://example.com/", status: 301, finalUrl: "https://example.com/home");
        var home = Page("https://example.com/home", links: [Link("https://example.com/home", "https://example.com/about", "main")]);
        var about = Page("https://example.com/about");

        var snapshot = Analyze([start, home, about], []);

        Assert.Equal(0, PageOf(snapshot, "/home").ClickDepth);
        Assert.Equal(1, PageOf(snapshot, "/about").ClickDepth);
        Assert.Equal(-1, snapshot.Pages.Single(page => page.Url == "https://example.com/").ClickDepth);
    }

    [Fact]
    public void A_second_search_console_import_replaces_the_first()
    {
        var snapshot = Analyze(
            [Page("https://example.com/", title: "Home"), Page("https://example.com/gone", title: "Gone")],
            []);
        var normalizer = new Crawling.UrlNormalizer(new Uri("https://example.com/"));
        var config = new GscConfig
        {
            LowImpressionThreshold = 10,
            StrikingDistanceMinImpressions = 1000,
            MissingKeywordMinImpressions = 1000
        };

        GscInsights.Apply(snapshot, new GscImport
        {
            Pages = [new GscPageMetric { Url = "https://example.com/gone", Clicks = 40, Impressions = 400 }],
            Inspections = [new GscInspection { Url = "https://example.com/gone", CoverageState = "Submitted and indexed" }]
        }, config, normalizer, []);
        GscInsights.Apply(snapshot, new GscImport
        {
            Pages = [new GscPageMetric { Url = "https://example.com/", Clicks = 7, Impressions = 70 }]
        }, config, normalizer, []);

        var home = snapshot.Pages.Single(page => page.Url == "https://example.com/");
        var gone = snapshot.Pages.Single(page => page.Url == "https://example.com/gone");
        Assert.Equal(7, home.Clicks);
        Assert.Equal(70, home.Impressions);
        Assert.Equal(0, gone.Clicks);
        Assert.Equal(0, gone.Impressions);
        Assert.Equal("", gone.CoverageState);
    }

    [Fact]
    public void Keyword_matching_uses_whole_words_and_scores_title_above_body()
    {
        var hits = KeywordAnalyzer.Analyze(
            [
                Page("https://example.com/catalog", title: "Bookmark catalog", text: "bookmark"),
                Page("https://example.com/shop", title: "Book shop near me", text: "book shop near me")
            ],
            [],
            ["book", "book shop"]);

        Assert.DoesNotContain(hits, hit => hit.Url.EndsWith("/catalog") && hit.Keyword == "book");
        var title = hits.Single(hit => hit.Url.EndsWith("/shop") && hit.Keyword == "book shop");
        Assert.Equal(1, title.TitleHits);
        Assert.True(title.Score > 10);
    }

    [Fact]
    public void SimHash_clusters_near_duplicate_text()
    {
        var words = string.Join(' ', Enumerable.Repeat("community reading group details for local visitors", 8));
        var same = SimHash.Compute(TextTokens.Tokenize(words));
        var close = SimHash.Compute(TextTokens.Tokenize(words + " tonight"));
        var other = SimHash.Compute(TextTokens.Tokenize(string.Join(' ', Enumerable.Repeat("unrelated bakery hours and sourdough", 8))));

        Assert.Equal(0, SimHash.Distance(same, same));
        Assert.True(SimHash.Distance(same, close) <= 3);
        Assert.True(SimHash.Distance(same, other) > 3);
    }

    [Fact]
    public void PageRank_rewards_inbound_links()
    {
        var scores = PageRankMath.Compute(
            ["a", "b", "c"],
            [("a", "c", 1d), ("b", "c", 1d), ("a", "b", 1d)]);

        Assert.True(scores["c"] > scores["a"]);
        Assert.Equal(1, scores.Values.Sum(), 5);
    }

    [Fact]
    public void What_if_removal_lowers_the_target_rank()
    {
        var snapshot = Analyze(
            [
                Page("https://example.com/", links: [Link("https://example.com/", "https://example.com/target", "main")]),
                Page("https://example.com/target", title: "Target")
            ],
            []);

        var warnings = new List<string>();
        var rows = WhatIfEngine.Apply(snapshot, [("remove", "https://example.com/", "https://example.com/target")], warnings);

        Assert.Empty(warnings);
        var target = rows.Single(row => row.Url.EndsWith("/target"));
        Assert.True(target.After < target.Before);
    }

    [Fact]
    public void Search_console_join_flags_striking_distance_and_missing_queries()
    {
        var snapshot = Analyze([Page("https://example.com/", title: "Home")], []);
        snapshot.Pages[0].IndexablePageRank = 0.5;
        var import = new GscImport
        {
            Pages =
            [
                new GscPageMetric { Url = "https://example.com/", Impressions = 1, Clicks = 0, Position = 12 },
                new GscPageMetric { Url = "https://example.com/missing", Impressions = 30, Clicks = 1, Position = 3 }
            ],
            Queries =
            [
                new GscQueryRow { Query = "book shop near me", Page = "https://example.com/", Impressions = 40, Position = 11, Clicks = 1 },
                new GscQueryRow { Query = "known", Page = "https://example.com/missing", Impressions = 5, Position = 3 }
            ]
        };

        GscInsights.Apply(snapshot, import, new GscConfig { LowImpressionThreshold = 10, StrikingDistanceMinImpressions = 20, MissingKeywordMinImpressions = 20 }, new Crawling.UrlNormalizer(new Uri("https://example.com/")), ["known"]);

        Assert.Contains(snapshot.Issues, issue => issue.Code == "high-pagerank-low-impressions");
        Assert.Contains(snapshot.Issues, issue => issue.Code == "striking-distance" && issue.Detail.Contains("book shop near me"));
        Assert.Contains(snapshot.Issues, issue => issue.Code == "query-missing-from-keywords");
        Assert.Contains(snapshot.Issues, issue => issue.Code == "gsc-page-not-crawled");
        Assert.True(snapshot.Issues[0].Priority >= snapshot.Issues[^1].Priority);
    }

    [Fact]
    public void Diff_reports_added_pages_and_opened_issues()
    {
        var older = Analyze([Page("https://example.com/", title: "Home")], []);
        var newer = Analyze(
            [
                Page("https://example.com/", title: "Home changed"),
                Page("https://example.com/new", title: "New")
            ],
            []);

        var diff = DiffBuilder.Compare(older, newer);

        Assert.Contains(diff.Added, page => page.Url.EndsWith("/new"));
        Assert.Contains(diff.Changed, change => change.Field == "title" && change.Url == "https://example.com/");
    }

    private static RunSnapshot Analyze(IReadOnlyList<PageSnapshot> pages, IReadOnlyCollection<string> keywords, CrawlConfig? config = null)
    {
        return new CrawlAnalyzer(config ?? new CrawlConfig()).Analyze(new CrawlResult
        {
            StartUrl = "https://example.com/",
            Host = "example.com",
            Pages = pages.ToList()
        }, keywords);
    }

    private static SnapshotPage PageOf(RunSnapshot snapshot, string suffix)
        => snapshot.Pages.Single(page => page.Url.EndsWith(suffix, StringComparison.Ordinal));

    private static PageSnapshot Page(string url, int status = 200, string title = "", string h1 = "", string text = "", string canonical = "", string metaRobots = "", string finalUrl = "", bool robotsAllowed = true, List<SnapshotLink>? links = null)
    {
        return new PageSnapshot
        {
            Url = url,
            FinalUrl = finalUrl.Length == 0 ? url : finalUrl,
            StatusCode = status,
            RobotsAllowed = robotsAllowed,
            Title = title,
            H1 = h1,
            VisibleText = text,
            WordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length,
            Canonical = canonical,
            MetaRobots = metaRobots,
            Links = links ?? []
        };
    }

    private static SnapshotLink Link(string from, string to, string region, string rel = "")
    {
        return new SnapshotLink
        {
            From = from,
            To = to,
            Region = region,
            Nofollow = rel == "nofollow",
            Weight = region == "main" ? 1 : 0.15,
            Count = 1,
            InRawHtml = true
        };
    }
}
