using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public sealed class AuthorityGraphTests
{
    private const string SITE = "https://example.test/";
    private const string A = SITE + "A";
    private const string B = SITE + "a";
    private const string C = SITE + "c";
    private const string D = SITE + "d";

    private static SnapshotPage Page(string url) => new()
    {
        Url = url, StatusCode = 200, Http = new() { MediaType = "text/html" }, Indexable = true
    };

    private static SnapshotLink Link(string from, string to, string region) =>
        new() { From = from, To = to, Region = region };

    private static RunSnapshot Crawl() => new()
    {
        StartUrl = SITE, Host = "example.test",
        Pages = [Page(A), Page(B), Page(C), Page(D)],
        Links = [Link(A, B, "nav"), Link(A, B, "footer"), Link(C, B, "header"),
            Link(D, B, "main"), Link(D, B, "nav"), Link(A, C, "main"), Link(C, D, "other")]
    };

    [Fact]
    public void Discount_counts_distinct_sources_and_never_demotes_a_main_winner()
    {
        var run = Crawl();
        run.Links[0].Count = 23;
        run.Links.Add(new() { From = A, To = B, Region = "main", Nofollow = true });
        var graph = AuthorityGraph.Build(run);
        Assert.Equal(5, graph.Edges.Count);
        var a = graph.Edges.Single(e => e.From == A && e.To == B);
        Assert.Equal(2, a.TemplateSources);
        Assert.Equal(0.4 / Math.Sqrt(2), a.DiscountedWeight, 12);
        Assert.True(a.EstimatedPlacement);
        var body = Assert.Single(graph.Edges, e => e.From == D);
        Assert.Equal(1, body.DiscountedWeight);
        Assert.Equal(1, body.MainWeight);
        var page = graph.Pages.Single(p => p.Url == B);
        Assert.Equal(3, page.Sources);
        Assert.Equal(1, page.MainSources);
        Assert.Equal(2d / 3, page.TemplateFraction);
        Assert.True(page.Discounted.Share < page.Placement.Share);
        Assert.True(page.Placement.Share < page.Equal.Share);
        Assert.Equal(1, graph.Pages.Sum(p => p.Equal.Share), 12);
        Assert.Equal(1, graph.Pages.Sum(p => p.Placement.Share), 12);
        Assert.Equal(1, graph.Pages.Sum(p => p.Discounted.Share), 12);
        Assert.Equal(1, graph.Pages.Sum(p => p.Main.Share), 12);
        run.Pages.Reverse();
        run.Links.Reverse();
        var replay = AuthorityGraph.Build(run);
        Assert.Equal(graph.Pages, replay.Pages);
        Assert.Equal(graph.Edges, replay.Edges);
    }

    [Fact]
    public void Excludes_non_html_failed_noindex_foreign_and_unfollowed_rows_before_folding()
    {
        var run = Crawl();
        run.Pages[0].Http = null;
        run.Pages[0].Title = "Legacy metadata";
        run.Pages[2].Http!.MediaType = "application/xml";
        run.Pages[3].MetaRobots = "noindex";
        run.Pages.AddRange([Page("https://other.test/a"),
            new() { Url = SITE + "redirect", StatusCode = 301, IndexableTarget = B },
            new() { Url = SITE + "failed", StatusCode = 200, Error = "timeout", Indexable = true, Title = "failed" },
            new() { Url = SITE + "gsc", StatusCode = 200, Indexable = true, GscOnly = true, Title = "Only GSC" }]);
        run.Links.AddRange([Link(A, SITE + "redirect", "main"), Link(B, B, "nav"),
            new() { From = B, To = A, External = true }, new() { From = B, To = A, Nofollow = true }]);
        var graph = AuthorityGraph.Build(run);
        Assert.False(graph.Preview);
        Assert.Equal(2, graph.Pages.Count);
        var edge = Assert.Single(graph.Edges);
        Assert.Equal(B, edge.To);
        Assert.Equal("main", edge.Region);
        Assert.Equal(SITE + "redirect", edge.RecordedTarget);
        Assert.Contains(graph.Scope, p => p.Url == A && p.HtmlEvidence.Contains("legacy"));
    }

    [Fact]
    public void Preview_uses_direct_endpoints_and_preserves_uncertain_recorded_main()
    {
        var run = Crawl();
        foreach (var page in run.Pages)
        {
            page.Indexable = false;
            page.IndexableReason = "noindex";
            page.IndexableTarget = "https://live.test/";
        }
        run.Links[3].Count = 2;
        var graph = AuthorityGraph.Build(run);
        Assert.True(graph.Preview);
        Assert.Equal(4, graph.Pages.Count);
        Assert.Contains(graph.Edges, e => e is { From: D, To: B, MainWeight: 1, EstimatedPlacement: true });
        run.Pages[0].IndexableReason = "canonicalized";
        Assert.Empty(AuthorityGraph.Build(run).Pages);
    }

    [Fact]
    public void Ranking_preserves_shares_but_ties_numerical_noise_at_different_scales()
    {
        double[] shares =
        [
            0.026839637832398375, 0.02683963783239838, 0.0268396378325,
            0.000000026839637832398375, 0.00000002683963783239838, 0.0000000268396378325
        ];
        var scores = AuthorityGraph.RankShares(shares);
        Assert.Equal(shares, scores.Select(s => s.Share));
        Assert.Equal([2.5, 2.5, 1, 5.5, 5.5, 4], scores.Select(s => s.Rank));
    }

    [Fact]
    public void No_main_edges_leave_a_uniform_tied_distribution_and_no_fake_navigation_fraction()
    {
        var run = Crawl();
        run.Links = [Link(A, B, "footer")];
        var graph = AuthorityGraph.Build(run);
        Assert.All(graph.Pages, p => Assert.Equal(new AuthorityScore(0.25, 2.5), p.Main));
        Assert.Null(graph.Pages.Single(p => p.Url == A).TemplateFraction);
        Assert.Equal(0.15, Assert.Single(graph.Edges).DiscountedWeight);
    }
}
