using Microsoft.Extensions.Logging.Abstractions;
using Neo4j.Driver;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class GraphRetentionTests
{
    private const string Site = "https://one.example";
    private const string Live = "production";
    private const string Older = "112233445566778899aabbccddeeff00";
    private const string Date = "2026-01-01T00:00:00.0000000Z";

    [Fact]
    public void Requires_explicit_scope_and_positive_keep_and_defaults_to_preview()
    {
        var config = new Neo4jConfig { Environment = Live };
        RetentionRequest Parse(params string[] args) => GraphRetentionCommand.Parse(config, args);
        Assert.Throws<InvalidOperationException>(() => Parse(Site, Live, "--keep", "1"));
        config.Enabled = true;
        Assert.Throws<ArgumentException>(() => Parse(Site, Live));
        config.KeepCompleted = 5;
        Assert.Equal(new(Site, Live, 5, null), Parse(Site, Live));
        Assert.Equal(new(Site, Live, 1, new string('A', 64)), Parse(Site, Live, "--apply", new string('A', 64), "--keep", "1"));
        Assert.Throws<ArgumentException>(() => Parse(Site, "Production"));
        Assert.Throws<ArgumentException>(() => Parse(Site, Live, "--apply"));
        Assert.Throws<ArgumentException>(() => Parse(Site, Live, "--apply", new string('X', 64)));
        Assert.Throws<ArgumentException>(() => Parse(Site, Live, "--keep", "1", "--keep", "2"));
        Assert.Throws<ArgumentException>(() => Parse(Site, Live, "--all", "true"));
        foreach (var invalid in new[] { "0", "-1", " 2", "2147483648", "bad" })
            Assert.Throws<ArgumentException>(() => Parse(Site, Live, "--keep", invalid));
        foreach (var invalid in new[] { "one.example", Site + "/", Site + "/../", Site + "?a", Site + "#b",
                     "https://user@one.example", "ftp://one.example" })
            Assert.Throws<ArgumentException>(() => Parse(invalid, Live));
    }

    [Fact]
    public void Requires_canonical_writer_identity_and_breaks_utc_ties_by_run_id()
    {
        var first = new CompletedRun(1, Older, Date, null, "Local", "Local", "NoEdges");
        var second = first with { Id = 2, RunId = "222233445566778899aabbccddeeff00" };
        var newest = first with { Id = 3, RunId = "012233445566778899aabbccddeeff00", CrawledAt = "2026-01-01T00:00:00.0000001Z" };
        Assert.Equal([newest, second, first], GraphRetention.Order([first, newest, second]));
        foreach (var invalid in new[] { "", "2026-02-31T00:00:00.0000000Z", Date.TrimEnd('Z'), Date + "Z" })
            Assert.Throws<InvalidDataException>(() => GraphRetention.Order([first with { CrawledAt = invalid }]));
        foreach (var invalid in new[] { Older, Older.ToUpperInvariant(), "", new string('0', 32) })
            Assert.Throws<InvalidDataException>(() => GraphRetention.Order([first, second with { RunId = invalid }]));
    }

    private sealed class DisposableRetentionFactAttribute : FactAttribute
    {
        public DisposableRetentionFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_RETENTION_BOLT")))
                Skip = "Requires a separate empty loopback Neo4j database for retention.";
        }
    }

    [DisposableRetentionFact]
    public async Task Retention_is_atomic_and_scoped_and_refuses_stale_or_foreign_data()
    {
        var uri = new Uri(Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_RETENTION_BOLT")!);
        Assert.True(uri.Scheme == "bolt" && uri.IsLoopback && uri.Port > 0 && uri.Port != 7687);
        var config = new Neo4jConfig { Enabled = true, Uri = uri.AbsoluteUri, Environment = Live,
            Password = Environment.GetEnvironmentVariable("PAGERANK_DISPOSABLE_RETENTION_PASSWORD") ?? throw new InvalidOperationException() };
        await using var driver = GraphDatabase.Driver(config.Uri, AuthTokens.Basic(config.User, config.Password));
        await using var session = driver.AsyncSession();
        async Task<long> Count(string pattern) =>
            (await (await session.RunAsync($"MATCH {pattern} RETURN count(*) AS total")).SingleAsync())["total"].As<long>();
        Assert.Equal(0, await Count("(n)"));
        await using var store = await Neo4jGraphStore.ConnectAsync(config, default);
        var old = new RunSnapshot
        {
            GraphRunId = Older, GraphEnvironment = Live, StartUrl = Site + "/", Host = "one.example",
            CrawledAt = DateTimeOffset.UnixEpoch,
            Pages = [new() { Url = Site, Canonical = Site + "/new",
                Redirects = [new() { From = Site + "/old", To = Site, StatusCode = 301 }] }],
            Links = [new() { From = Site, To = "https://other.example/", External = true, Region = "main", Count = 1 }],
            Keywords = ["tea"], KeywordHits = [new() { Url = Site, Keyword = "tea", Score = 1 }],
            Queries = [new() { Query = "tea", Page = Site, Clicks = 1, Impressions = 2 }]
        };
        await store.PublishAsync(old, config, NullLogger.Instance, default);
        old.Pages.Add(new() { Url = Site + "/search", GscOnly = true, HasSearchPerformanceRow = true, CoverageState = "Indexed" });
        await store.UpdateGscAsync(old, config, default);
        async Task Run(string cypher) => await (await session.RunAsync(cypher, new { id = Older, site = Site })).ConsumeAsync();
        await Run("""
            UNWIND [
              [$site, 'production', 'Complete'], [$site, 'production', 'Complete'],
              [$site, 'preview', 'Complete'], ['http://one.example', 'production', 'Complete'],
              [$site, 'production', 'Loading'], [$site, 'production', 'Failed'], [$site, 'production', 'Cancelled']
            ] AS row
            CREATE (r:CrawlRun {RunId: replace(randomUUID(), '-', ''), Site: row[0], Environment: row[1],
                Status: row[2], CrawledAt: '2026-01-01T00:00:00.0000000Z',
                RawSource: 'Local', IndexableSource: 'Local', Communities: 'NoEdges'})
            CREATE (:Page {RunId: r.RunId, Url: $site})
            """);
        await Run("CREATE (:Page {Url: $site})-[:LEGACY]->(:CrawlRun {Status: 'Complete'})");
        var request = GraphRetentionCommand.Parse(config, [Site, Live, "--keep", "1"]);
        Task<RetentionPlan> Check(string? approval = null) =>
            GraphRetention.ExecuteAsync(config, request with { Approval = approval }, default);
        var preview = await Check();
        Assert.Equal(3, preview.History.Length);
        Assert.Equal(2, preview.Expired.Count);
        Assert.Equal(5, preview.Edges.Count);
        Assert.Equal(10, preview.Nodes.Count);
        var before = await Count("(n)");
        async Task Reject(string change, string restore)
        {
            await Run(change);
            await Assert.ThrowsAsync<InvalidDataException>(() => Check());
            await Assert.ThrowsAsync<InvalidDataException>(() => Check(preview.Hash));
            await Run(restore);
            Assert.Equal(before, await Count("(n)"));
            Assert.Equal(6, await Count("()-[]->()"));
        }

        const string retained = "MATCH (r:CrawlRun {Site: $site, Status: 'Complete', Environment: 'production'}) WITH r ORDER BY r.CrawledAt DESC, r.RunId DESC LIMIT 1 ";
        await Reject(retained + "SET r.Other = 1", retained + "REMOVE r.Other");
        await Reject(retained + "SET r.SearchUpdatedAt = toString(datetime())", retained + "REMOVE r.SearchUpdatedAt");
        const string page = "MATCH (p:Page {RunId: $id, Url: $site}) ";
        await Reject(page + "SET p.StatusCode = 'manual'", page + "SET p.StatusCode = 0");
        await Reject(page + "REMOVE p.Captured", page + "SET p.Captured = true");
        await Reject(page + "CREATE (:Page {RunId: $id, Url: $site})", page + "WHERE p.Captured IS NULL DELETE p");
        await Reject(page + "CREATE (p)-[:LINKS {Count: 'manual'}]->(p)", page + "MATCH (p)-[e:LINKS]->(p) DELETE e");
        const string placement = "MATCH (:Page {RunId: $id})-[e:LINKS]->(:External) ";
        await Reject(placement + "SET e.Count = 'manual'", placement + "SET e.Count = 1");
        await Reject(placement + "REMOVE e.InRawHtml", placement + "SET e.InRawHtml = false");
        const string redirect = "MATCH (:Page {RunId: $id})-[e:REDIRECTS_TO]->() ";
        await Reject(redirect + "SET e.StatusCode = '301'", redirect + "SET e.StatusCode = 301");
        const string hit = "MATCH (:Page {RunId: $id})-[e:TARGETS]->() ";
        await Reject(hit + "SET e.Url = 'other'", hit + "SET e.Url = $site");
        await Reject(hit + "SET e.Keyword = 'other'", hit + "SET e.Keyword = 'tea'");
        await Reject(hit + "REMOVE e.BodyCount", hit + "SET e.BodyCount = 0");
        const string rank = "MATCH (:Query {RunId: $id})-[e:RANKS]->() ";
        await Reject(rank + "REMOVE e.Impressions, e.Ctr, e.Position", rank + "SET e.Impressions = 2.0, e.Ctr = 0.0, e.Position = 0.0");
        Assert.Equal(preview.Hash, (await Check()).Hash);
        await Run("MATCH (r:CrawlRun {Site: $site, Status: 'Complete'}) WHERE r.RunId <> $id REMOVE r.RawSource");
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(preview.Hash));
        await Run("MATCH (r:CrawlRun {Site: $site, Status: 'Complete'}) WHERE r.RunId <> $id SET r.RawSource = 'Local'");
        await Run("MATCH (r:CrawlRun {Site: $site, Status: 'Loading'}) SET r.Status = 'Complete', r.CrawledAt = '2027-01-01T00:00:00.0000000Z'");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Check(preview.Hash));
        await Run("MATCH (r:CrawlRun {CrawledAt: '2027-01-01T00:00:00.0000000Z'}) SET r.Status = 'Loading'");
        await Run("MATCH (p:Page {RunId: $id, Url: $site}) SET p.Title = 'replacement'");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Check(preview.Hash));
        var revised = await Check();
        Assert.NotEqual(revised.Hash, preview.Hash);
        await Run("MATCH (p:Page {RunId: $id, Url: $site}), (x:Page) WHERE x.RunId IS NULL CREATE (x)-[:LINKS {Count: 1}]->(p)");
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(revised.Hash));
        Assert.Equal(before, await Count("(n)"));
        Assert.Equal(7, await Count("()-[r]->()"));
        await Run("MATCH (x:Page)-[r:LINKS]->(:Page {RunId: $id}) WHERE x.RunId IS NULL DELETE r");
        await Run("MATCH (p:Page {RunId: $id, Url: $site}) SET p:Foreign");
        await Assert.ThrowsAsync<InvalidDataException>(() => Check());
        await Run("MATCH (p:Page {RunId: $id, Url: $site}) REMOVE p:Foreign SET p.Site = 'foreign'");
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(revised.Hash));
        await Run("MATCH (p:Page {RunId: $id, Url: $site}) REMOVE p.Site");
        await Run("MATCH (p:Page {RunId: $id, Url: $site}) CREATE (p)-[:OTHER]->(p)");
        await Assert.ThrowsAsync<InvalidDataException>(() => Check());
        await Run("MATCH (:Page {RunId: $id})-[e:OTHER]->() DELETE e");
        await store.UpdateGscAsync(old, config, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Check(revised.Hash));
        var final = await Check();
        await Check(final.Hash);
        Assert.Equal(before - final.Nodes.Count, await Count("(n)"));
        Assert.Equal(1, await Count("()-[:LEGACY]->()"));
        Assert.Equal(2, await Count("(n) WHERE n.RunId IS NULL"));
        Assert.Equal(3, await Count("(n:CrawlRun) WHERE n.Status <> 'Complete'"));
        Assert.Equal(1, await Count("(n:CrawlRun {Environment: 'preview'})"));
        Assert.Equal(1, await Count("(n:CrawlRun {Site: 'http://one.example'})"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Check(final.Hash));
        var repeat = await Check();
        Assert.Empty(repeat.Expired);
        Assert.Equal(preview.History[0], Assert.Single(repeat.History));
    }
}
