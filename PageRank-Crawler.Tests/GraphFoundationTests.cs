using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class GraphFoundationTests
{
    [Fact]
    public async Task Disabled_or_cancelled_storage_never_attempts_a_connection()
    {
        var disabled = new Neo4jConfig { Uri = "not a URI" };
        Assert.False(disabled.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Neo4jGraphStore.ConnectAsync(disabled, default));
        var snapshot = ReportFixtures.Run();
        snapshot.Pages = [new() { Url = snapshot.StartUrl, PageRank = 1, PageRankSource = "Local" }];
        Assert.Null(await CrawlCommand.TryPublishGraphAsync(disabled, snapshot, NullLogger.Instance, default));
        disabled.Enabled = true;
        Assert.Null(await CrawlCommand.TryPublishGraphAsync(disabled, snapshot, NullLogger.Instance, default));
        Assert.Equal(1, snapshot.Pages[0].PageRank);
        Assert.Equal("Local", snapshot.Pages[0].PageRankSource);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Neo4jGraphStore.ConnectAsync(disabled, new(true)));
        await Assert.ThrowsAsync<UriFormatException>(() => Neo4jGraphStore.ConnectAsync(disabled, default));
    }

    [Fact]
    public async Task Scope_and_regional_evidence_survive_replay_without_giving_extra_votes()
    {
        var run = ReportFixtures.Run();
        run.GraphRunId = Guid.NewGuid().ToString("N");
        run.GraphEnvironment = "review";
        var config = new Neo4jConfig { Environment = "review" };
        var home = new Uri(run.StartUrl);
        var page = PageExtractor.FromHtml("""
            <main><a href="/A" rel="nofollow">Ignore</a></main>
            <footer><a href="/A">One</a><a href="/A">Two</a></footer>
            """, home);
        run.Links = PageExtractor.AggregateLinks(run.StartUrl, page, page, false, new(home));
        run.Pages = [new() { Url = run.StartUrl, StatusCode = 200, Indexable = true }, new() { Url = run.StartUrl + "A", StatusCode = 200, Indexable = true }];
        var path = Directory.CreateTempSubdirectory();
        try
        {
            await RunSnapshotStore.SaveAsync(run, path.FullName, default, updateLatest: false);
            var replay = RunSnapshotStore.Load(Path.Combine(path.FullName, "snapshot.json"));
            Assert.Equal(GraphScope.From(run, config), GraphScope.From(replay, config));
            var edge = Assert.Single(replay.Links);
            Assert.Equal("footer", edge.Region);
            Assert.Equal(3, edge.Count);
            Assert.False(edge.Nofollow);
            Assert.Equal(.15, Assert.Single(RankGraph.IndexableEdges(replay)).Weight);
            Assert.Equal("Ignore", Assert.Single(edge.ByRegion(), p => p.Nofollow && p.Region == "main").AnchorText);
            Assert.Equal(2, Assert.Single(edge.ByRegion(), p => !p.Nofollow && p.Region == "footer").Count);
            Assert.False(EditorialPages.From(replay).HasEdges);
            Assert.Throws<InvalidDataException>(() => GraphScope.From(replay, new() { Environment = "production" }));
            Assert.Throws<InvalidDataException>(() => GraphScope.From(ReportFixtures.Run(), config));
        }
        finally
        {
            path.Delete(true);
        }
    }

    [Fact]
    public void Preview_diagnostics_never_make_content_indexable()
    {
        var snapshot = new RunSnapshot
        {
            Pages = [
                new() { Url = "a", StatusCode = 200, IndexableReason = "noindex" },
                new() { Url = "b", StatusCode = 200, IndexableReason = "noindex" },
                new() { Url = "c", StatusCode = 200, IndexableReason = "noindex", Http = new() { MediaType = "image/png" } },
                new() { Url = "d", StatusCode = 500, IndexableReason = "noindex" },
                new() { Url = "e", StatusCode = 200, IndexableReason = "noindex", GscOnly = true }
            ],
            Links = [new() { From = "a", To = "b", Region = "main" }]
        };
        var result = EditorialPages.From(snapshot);
        Assert.True(result.Preview);
        Assert.True(result.HasEdges);
        Assert.True(result.Urls.SetEquals(["a", "b"]));
        Assert.All(snapshot.Pages, p => Assert.False(p.Indexable));
        snapshot.Pages[0].MetaRobots = "none";
        Assert.False(EditorialPages.From(snapshot).HasEdges);
        snapshot.Pages[0].MetaRobots = "";
        snapshot.Pages[0].Indexable = true;
        snapshot.Pages[0].IndexableReason = "indexable";
        Assert.False(EditorialPages.From(snapshot).HasEdges);
    }

    [Fact]
    public void Reject_partial_nonfinite_and_foreign_scores_before_applying_any_results()
    {
        var snapshot = new RunSnapshot { Pages = [new() { Url = "a", PageRank = 1, Indexable = true }] };
        var match = new GraphAnalytics.ScoreRow { Url = "a", Raw = 0.23, Weighted = 0.45 };
        Assert.Throws<InvalidDataException>(() => GraphAnalytics.Validate(snapshot, [], true, true));
        Assert.Throws<InvalidDataException>(() => GraphAnalytics.Validate(snapshot, [match, new() { Url = "A" }], true, true));
        Assert.Throws<InvalidDataException>(() => GraphAnalytics.Validate(snapshot, [new() { Url = "a", Raw = double.NaN }], true, true));
        Assert.Throws<InvalidDataException>(() => GraphAnalytics.Validate(snapshot, [new() { Url = "a", Weighted = -1 }], true, true));
        Assert.Equal((1d, .45), GraphAnalytics.Validate(snapshot, [match], false, true).Values["a"]);
        Assert.Equal(1, snapshot.Pages[0].PageRank);
    }

    [Fact]
    public async Task Release_projection_after_cancellation_or_failed_write()
    {
        using var source = new CancellationTokenSource();
        var dropped = new List<string>();
        await Assert.ThrowsAsync<OperationCanceledException>(() => GraphAnalytics.WithProjectionAsync(
            "cancelled", _ => source.CancelAsync(), _ => throw new InvalidOperationException(),
            name => { dropped.Add(name); return Task.CompletedTask; }, source.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => GraphAnalytics.WithProjectionAsync(
            "failed", _ => Task.CompletedTask, _ => throw new InvalidOperationException(),
            name => { dropped.Add(name); return Task.CompletedTask; }, default));
        Assert.Equal(["cancelled", "failed"], dropped);
    }
}
