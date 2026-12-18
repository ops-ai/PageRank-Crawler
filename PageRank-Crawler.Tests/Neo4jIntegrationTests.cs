using Microsoft.Extensions.Logging.Abstractions;
using Neo4jClient;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class Neo4jIntegrationTests
{
    private const string Home = "https://shared.example/";
    private const string Target = Home + "Target";

    private sealed class DisposableDatabaseFactAttribute : FactAttribute
    {
        public DisposableDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_BOLT")))
                Skip = "Supply a fresh disposable Neo4j + GDS instance to run this fixture.";
        }
    }

    private static RunSnapshot Run(string host, string environment, bool preview = false) => new()
    {
        GraphRunId = Guid.NewGuid().ToString("N"), GraphEnvironment = environment,
        Host = host, StartUrl = $"https://{host}/", CrawledAt = DateTimeOffset.UnixEpoch,
        Pages = [
            new() { Url = Home, StatusCode = 200, Indexable = !preview, IndexableReason = preview ? "noindex" : "indexable",
                PageRank = 0.5, Clicks = 2, Redirects = [new() { From = Home + "old", To = Home, StatusCode = 301 }] },
            new() { Url = Target, StatusCode = 200, Indexable = !preview, IndexableReason = preview ? "noindex" : "indexable", PageRank = 0.5 },
            new() { Url = Home + "alias", StatusCode = 200, Canonical = Target, IndexableTarget = Target }
        ],
        Links = [
            new() { From = Home, To = Target, Region = "main", Count = 2,
                Placements = [new("main", false, "article", 1, 1), new("nav", true, "menu", 1, .4)] },
            new() { From = Home, To = Home + "alias", Region = "footer", Weight = .15 },
            new() { From = Target, To = "https://outside.example/", Region = "main", External = true }
        ],
        Keywords = ["tea"], KeywordHits = [new() { Url = Home, Keyword = "tea", Score = 10 }],
        Queries = [new() { Query = "tea", Page = Home, Clicks = 2, Impressions = 10 }]
    };

    [DisposableDatabaseFact]
    public async Task Runs_and_search_imports_are_isolated_and_projections_are_released()
    {
        var uri = new Uri(Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_BOLT")!);
        Assert.True(uri.Scheme == "bolt" && uri.IsLoopback && uri.Port > 0 && uri.Port != 7687);
        var config = new Neo4jConfig { Enabled = true, Uri = uri.AbsoluteUri, Environment = "live",
            Password = Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_PASSWORD") ?? throw new InvalidOperationException() };
        using var client = new BoltGraphClient(uri, config.User, config.Password);
        await client.ConnectAsync();
        Assert.Equal(0, (await client.Cypher.Match("(n)").Return<long>("count(n)").ResultsAsync).Single());
        await client.Cypher.Create("(:Page {Url: $home, PageRank: 999})").WithParam("home", Home).ExecuteWithoutResultsAsync();
        await using var store = await Neo4jGraphStore.ConnectAsync(config, default);
        var first = Run("one.example", "live");
        var second = Run("one.example", "live");
        var otherSite = Run("two.example", "live");
        var preview = Run("one.example", "preview", true);
        foreach (var run in new[] { first, second, otherSite, preview })
        {
            config.Environment = run.GraphEnvironment!;
            var graph = await store.PublishAsync(run, config, NullLogger.Instance, default);
            Assert.Equal(run == preview ? "Preview" : "Indexable", graph.LouvainStatus);
            Assert.NotNull(graph.Communities);
            Assert.Equal(2, graph.Communities.Count);
            Assert.Equal(graph.Communities[Home], graph.Communities[Target]);
            var scores = graph.Scores;
            Assert.NotNull(scores);
            Assert.True(scores.Raw);
            Assert.Equal(run != preview, scores.Weighted);
            Assert.Equal(3, scores.Values.Count);
            Assert.True(scores.Values[Home].PageRank < scores.Values[Target].PageRank);
            Assert.Equal(2, await Count("(p:Page) WHERE p.RunId = $id AND p.Community IS NOT NULL", run));
            Assert.Equal(2, await Count("(a:Page)-[l:LINKS]->(b:Page) WHERE a.RunId = $id AND b.RunId = $id AND b.Url ENDS WITH 'Target'", run));
            Assert.Equal(1, await Count("(a:Page)-[:LINKS]->(e:External) WHERE a.RunId = $id AND e.RunId = $id", run));
            Assert.Equal(1, await Count("(a:Page)-[:REDIRECTS_TO]->(b:Page) WHERE a.RunId = $id AND b.RunId = $id", run));
            Assert.Equal(1, await Count("(a:Page)-[:CANONICAL_TO]->(b:Page) WHERE a.RunId = $id AND b.RunId = $id", run));
            Assert.Equal(1, await Count("(a:Page)-[:TARGETS]->(k:Keyword) WHERE a.RunId = $id AND k.RunId = $id", run));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => store.UpdateGscAsync(first, config, default));
        config.Environment = "live";
        var interrupted = Run("one.example", "live");
        interrupted.Pages.Add(interrupted.Pages[0]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.PublishAsync(interrupted, config, NullLogger.Instance, default));
        Assert.Equal(1, await Count("(r:CrawlRun) WHERE r.RunId = $id AND r.Status = 'Failed'", interrupted));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateGscAsync(interrupted, config, default));
        await Assert.ThrowsAnyAsync<Exception>(() => store.PublishAsync(first, config, NullLogger.Instance, default));
        Assert.Equal(1, await Count("(r:CrawlRun) WHERE r.RunId = $id AND r.Status = 'Complete'", first));
        otherSite.GraphRunId = first.GraphRunId;
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateGscAsync(otherSite, config, default));

        first.Pages[1].HasSearchPerformanceRow = true;
        first.Pages[1].LastObservedImpressionDate = "2026-12-01";
        first.Pages[2].InspectedAt = DateTimeOffset.UnixEpoch;
        first.Pages[2].CoverageState = "Indexed";
        first.Pages[2].GoogleCrawledAs = "MOBILE";
        first.Pages.Add(new() { Url = Home + "missing", GscOnly = true });
        first.Queries.Add(new() { Query = "tea", Page = Home, Clicks = 3, Impressions = 6, Ctr = .5, Position = 4 });
        await store.UpdateGscAsync(first, config, default);
        await store.UpdateGscAsync(first, config, default);
        const string missing = "p.HasSearchPerformanceRow IS NULL AND p.Clicks IS NULL AND p.Impressions IS NULL AND p.Ctr IS NULL AND p.AvgPosition IS NULL";
        Assert.Equal(1, await Count($"(p:Page) WHERE p.RunId = $id AND p.Url ENDS WITH 'missing' AND {missing}", first));
        Assert.Equal(1, await Count($"(p:Page) WHERE p.RunId = $id AND {missing} AND p.CoverageState = 'Indexed' AND p.InspectedAt IS NOT NULL AND p.GoogleCrawledAs = 'MOBILE'", first));
        Assert.Equal(1, await Count("(p:Page) WHERE p.RunId = $id AND p.HasSearchPerformanceRow AND p.Clicks = 0 AND p.Impressions = 0 AND p.Ctr = 0 AND p.AvgPosition = 0", first));
        Assert.Equal(1, await Count("(p:Page) WHERE p.RunId = $id AND p.Clicks = 2 AND p.HasSearchPerformanceRow IS NULL AND p.Ctr IS NULL", first));
        Assert.Equal(2, await Count("(q:Query)-[:RANKS]->(p:Page) WHERE q.RunId = $id AND p.RunId = $id AND q.Text = 'tea'", first));
        Assert.Equal(1, await Count("(q:Query)-[r:RANKS]->(p:Page) WHERE q.RunId = $id AND p.RunId = $id AND r.Clicks = 3 AND r.Ctr = 0.5 AND r.Position = 4", first));
        Assert.Equal(1, await Count("(q:Query)-[r:RANKS]->(p:Page) WHERE q.RunId = $id AND p.RunId = $id AND r.Clicks = 2", first));
        Assert.Equal(0, await Count("(p:Page) WHERE p.RunId <> $id AND p.Clicks IS NOT NULL", first));
        first.Queries.Clear();
        first.Pages[1].HasSearchPerformanceRow = null;
        first.Pages[1].LastObservedImpressionDate = null;
        first.Pages[2].InspectedAt = null;
        first.Pages[2].CoverageState = "";
        first.Pages[2].GoogleCrawledAs = null;
        await store.UpdateGscAsync(first, config, default);
        Assert.Equal(1, await Count($"(p:Page) WHERE p.RunId = $id AND p.Url ENDS WITH 'Target' AND {missing} AND p.LastObservedImpressionDate IS NULL", first));
        Assert.Equal(0, await Count("(p:Page) WHERE p.RunId = $id AND (p.InspectedAt IS NOT NULL OR p.GoogleCrawledAs IS NOT NULL OR p.CoverageState IS NOT NULL)", first));
        Assert.Equal(0, await Count("(q:Query)-[:RANKS]->() WHERE q.RunId = $id", first));
        Assert.Equal(1, await Count("(n:Page) WHERE n.PageRank = 999 AND n.RunId IS NULL AND $id IS NOT NULL", first));
        Assert.Equal(0, await Count("(a)-[]->(b) WHERE a.RunId = $id AND a.RunId <> b.RunId", first));
        var nofollow = Run("one.example", "live");
        nofollow.Pages[0].MetaRobots = "nofollow";
        nofollow.Links.Add(new() { From = Target, To = Home, Region = "main", Nofollow = true });
        var noGraph = await store.PublishAsync(nofollow, config, NullLogger.Instance, default);
        Assert.Equal("NoEdges", noGraph.LouvainStatus);
        Assert.Null(noGraph.Communities);
        Assert.Equal(0, (await client.Cypher.Call("gds.graph.list()").Yield("graphName").Return<long>("count(graphName)").ResultsAsync).Single());

        async Task<long> Count(string pattern, RunSnapshot run) =>
            (await client.Cypher.Match(pattern).WithParam("id", run.GraphRunId!).Return<long>("count(*)").ResultsAsync).Single();
    }
}
