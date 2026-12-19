using Microsoft.Extensions.Logging;
using Neo4jClient;
using Neo4jClient.Cypher;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Graph;

internal sealed record GraphScope(string RunId, string Site, string Environment, string CrawledAt)
{
    public static GraphScope From(RunSnapshot snapshot, Neo4jConfig config)
    {
        if (!Guid.TryParseExact(snapshot.GraphRunId, "N", out var id) || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(config.Environment) || snapshot.GraphEnvironment != config.Environment.Trim())
            throw new InvalidDataException("Missing or mismatched graph identity.");

        var start = new Uri(snapshot.StartUrl);
        if (!start.Host.Equals(snapshot.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Snapshot host does not match its start URL.");
        return new(id.ToString("N"), start.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped), snapshot.GraphEnvironment,
            snapshot.CrawledAt.UtcDateTime.ToString("O"));
    }
}

internal sealed record PublishedGraph(GraphScores? Scores, string LouvainStatus, Dictionary<string, long>? Communities);

internal sealed class Neo4jGraphStore(BoltGraphClient client) : IAsyncDisposable
{
    public static async Task<Neo4jGraphStore> ConnectAsync(Neo4jConfig config, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!config.Enabled) throw new InvalidOperationException("Neo4j is disabled.");
        var client = new BoltGraphClient(new Uri(config.Uri), config.User, config.Password);
        try
        {
            await client.ConnectAsync().WaitAsync(token);
            return new(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // RunId is globally unique. Acquiring it precedes every batch, so a duplicate
    // import can neither append to nor invalidate a previously completed run.
    public async Task<PublishedGraph> PublishAsync(RunSnapshot snapshot, Neo4jConfig config, ILogger logger, CancellationToken token)
    {
        var scope = GraphScope.From(snapshot, config);
        token.ThrowIfCancellationRequested();
        await client.Cypher.Create("CONSTRAINT IF NOT EXISTS FOR (r:CrawlRun) REQUIRE r.RunId IS UNIQUE")
            .ExecuteWithoutResultsAsync();
        foreach (var (label, key) in new[] { ("Page", "Url"), ("External", "Url"), ("Keyword", "Keyword"), ("Query", "Text") })
        {
            token.ThrowIfCancellationRequested();
            await client.Cypher.Create($"INDEX IF NOT EXISTS FOR (n:{label}) ON (n.RunId, n.{key})")
                .ExecuteWithoutResultsAsync();
        }

        token.ThrowIfCancellationRequested();
        await client.Cypher.Create("(run:CrawlRun {RunId: $RunId, Site: $Site, Environment: $Environment, CrawledAt: $CrawledAt, Status: 'Loading'})")
            .WithParams(new { scope.RunId, scope.Site, scope.Environment, scope.CrawledAt }).ExecuteWithoutResultsAsync();
        try
        {
            var editorial = EditorialPages.From(snapshot);
            await WriteAsync(scope.RunId, snapshot, editorial, token);
            var analytics = new GraphAnalytics(client, scope.RunId);
            GraphScores? scores = null;
            var communities = "NoEdges";
            Dictionary<string, long>? assignments = null;
            try
            {
                scores = await analytics.PageRankAsync(snapshot, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("GDS PageRank unavailable for {RunId} ({Failure}). Keeping local scores.", scope.RunId, ex.GetType().Name);
            }
            try
            {
                if (editorial.HasEdges)
                {
                    assignments = await analytics.CommunitiesAsync(editorial, token);
                    communities = editorial.Preview ? "Preview" : "Indexable";
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                communities = "Unavailable";
                logger.LogWarning("GDS Louvain unavailable for {RunId} ({Failure}).", scope.RunId, ex.GetType().Name);
            }

            // A partial GDS write must never override the local scores. Publish
            // all results and the run marker in the same transaction.
            token.ThrowIfCancellationRequested();
            await client.Cypher.Match("(run:CrawlRun {RunId: $RunId, Status: 'Loading'})")
                .Set("run.Status = 'Complete', run.RawSource = $raw, run.IndexableSource = $weighted, run.Communities = $communities")
                .With("run")
                .Match("(p:Page {RunId: run.RunId, Captured: true})")
                .Set("""
                    p.PageRank = CASE WHEN $raw = 'Neo4j' THEN p.GdsRaw ELSE p.PageRank END,
                    p.IndexablePageRank = CASE WHEN $weighted = 'Neo4j' AND p.Indexable THEN p.GdsWeighted ELSE p.IndexablePageRank END,
                    p.Community = CASE WHEN $communities IN ['Indexable', 'Preview'] THEN p.GdsCommunity END
                    """)
                .Remove("p.GdsRaw, p.GdsWeighted, p.GdsCommunity")
                .WithParams(new { scope.RunId, raw = scores?.Raw == true ? "Neo4j" : "Local",
                    weighted = scores?.Weighted == true ? "Neo4j" : "Local", communities })
                .ExecuteWithoutResultsAsync();
            return new(scores, communities, assignments);
        }
        catch
        {
            // A lost connection can leave Loading behind. Readers always require Complete.
            try
            {
                await client.Cypher.Match("(run:CrawlRun {RunId: $RunId, Status: 'Loading'})")
                    .Set("run.Status = $status")
                    .WithParams(new { scope.RunId, status = token.IsCancellationRequested ? "Cancelled" : "Failed" })
                    .ExecuteWithoutResultsAsync();
            }
            catch (Exception)
            {
                logger.LogWarning("Could not mark interrupted graph run {RunId}.", scope.RunId);
            }
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task WriteAsync(string runId, RunSnapshot snapshot, EditorialPages editorial, CancellationToken token)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in snapshot.Pages)
            if (string.IsNullOrWhiteSpace(page.Url) || !unique.Add(page.Url))
                throw new InvalidDataException("Missing or duplicate page URL.");
        var pages = snapshot.Pages.Where(p => !p.GscOnly).Select(p => new
        {
            p.Url, p.FinalUrl, p.StatusCode, p.Depth, p.ClickDepth, p.InSitemap, p.RobotsAllowed,
            p.Indexable, p.IndexableReason, p.IndexableTarget, p.PageRank, p.IndexablePageRank,
            p.InboundLinks, p.OutboundLinks, p.Title, p.MetaDescription, p.H1, p.Canonical, p.MetaRobots,
            p.XRobotsTag, p.WordCount, p.RawWordCount, p.RenderedOnlyLinks, p.JsonLdTypes, p.LayoutDuration,
            p.ScriptDuration, p.TaskDuration, p.JsHeapUsedSize, p.JsHeapTotalSize, p.Nodes, p.JsEventListeners, p.Error,
            Captured = true, Editorial = editorial.Urls.Contains(p.Url), EditorialSource = editorial.Sources.Contains(p.Url)
        });
        await BatchAsync(pages, q => q.Create("(p:Page {RunId: $runId})").Set("p += row"));

        foreach (var external in new[] { false, true })
        {
            var label = external ? "External" : "Page";
            var rows = snapshot.Links.Where(l => l.External == external).SelectMany(edge =>
                edge.ByRegion().Select(l => new
                {
                    l.From, l.To, l.AnchorText, l.Region, l.Nofollow, l.Weight, l.Count, l.InRawHtml,
                    // Only the aggregate's best followed placement contributes to weighted PageRank.
                    RankWeight = !l.Nofollow && l.Region == edge.Region ? (edge.Weight > 0 ? edge.Weight : 1d) : (double?)null
                }));
            await BatchAsync(rows, q => q.Merge("(a:Page {RunId: $runId, Url: row.From})")
                .Merge($"(b:{label} {{RunId: $runId, Url: row.To}})")
                .Create("(a)-[r:LINKS]->(b)")
                .Set("""
                    r.AnchorText = row.AnchorText, r.Nofollow = row.Nofollow, r.Region = row.Region,
                    r.InRawHtml = row.InRawHtml, r.Count = row.Count, r.Weight = row.Weight, r.RankWeight = row.RankWeight
                    """));
        }

        await BatchAsync(snapshot.Pages.SelectMany(p => p.Redirects).DistinctBy(h => (h.From, h.To)), q =>
            q.Merge("(a:Page {RunId: $runId, Url: row.From})").Merge("(b:Page {RunId: $runId, Url: row.To})")
                .Create("(a)-[:REDIRECTS_TO {StatusCode: row.StatusCode}]->(b)"));
        await BatchAsync(snapshot.Pages.Where(p => p.Canonical.Length > 0 && p.Canonical != p.Url)
            .Select(p => new { p.Url, p.Canonical }), q =>
            q.Match("(a:Page {RunId: $runId, Url: row.Url})").Merge("(b:Page {RunId: $runId, Url: row.Canonical})")
                .Create("(a)-[:CANONICAL_TO]->(b)"));

        await BatchAsync(snapshot.Keywords.Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 0).Distinct(),
            q => q.Merge("(k:Keyword {RunId: $runId, Keyword: row})"));
        await BatchAsync(snapshot.KeywordHits, q =>
            q.Merge("(p:Page {RunId: $runId, Url: row.Url})").Merge("(k:Keyword {RunId: $runId, Keyword: row.Keyword})")
                .Create("(p)-[r:TARGETS]->(k)").Set("r += row"));

        async Task BatchAsync<T>(IEnumerable<T> items, Func<ICypherFluentQuery, ICypherFluentQuery> write)
        {
            foreach (var chunk in items.Chunk(200))
            {
                token.ThrowIfCancellationRequested();
                await write(client.Cypher.Unwind(chunk, "row").WithParam("runId", runId)).ExecuteWithoutResultsAsync();
            }
        }
    }

    public async Task UpdateGscAsync(RunSnapshot snapshot, Neo4jConfig config, CancellationToken token)
    {
        var scope = GraphScope.From(snapshot, config);
        // Match the workbook's PerformanceValue semantics. Older snapshots can
        // contain observations without the marker, but cannot prove a zero.
        static double? Metric(SnapshotPage page, double value) =>
            page.HasSearchPerformanceRow == true || value != 0 ? value : null;
        static string? Observed(string? value) => string.IsNullOrEmpty(value) ? null : value;

        var pages = snapshot.Pages.Select(page => new
        {
            page.Url, page.HasSearchPerformanceRow, page.LastObservedImpressionDate,
            Clicks = Metric(page, page.Clicks),
            Impressions = Metric(page, page.Impressions),
            Ctr = Metric(page, page.Ctr),
            AvgPosition = Metric(page, page.AvgPosition),
            CoverageState = Observed(page.CoverageState),
            IndexVerdict = Observed(page.IndexVerdict),
            GoogleCanonical = Observed(page.GoogleCanonical),
            LastCrawlTime = Observed(page.LastCrawlTime),
            InspectedAt = page.InspectedAt?.ToString("O"),
            page.GoogleCrawledAs, page.GooglePageFetchState
        }).ToArray();
        var queries = snapshot.Queries.Where(q => q.Page.Length > 0).ToArray();
        token.ThrowIfCancellationRequested();
        // One transaction replaces only this run's search evidence. Subqueries
        // preserve the parent row even when the new import has no queries.
        var count = await client.Cypher.Match("""
            (run:CrawlRun {RunId: $RunId, Site: $Site, Environment: $Environment, CrawledAt: $CrawledAt, Status: 'Complete'})
            SET run.SearchUpdatedAt = datetime()
            WITH run
            CALL {
                WITH run
                MATCH (:Query {RunId: run.RunId})-[old:RANKS]->(:Page {RunId: run.RunId})
                DELETE old
            }
            CALL {
                WITH run
                MATCH (p:Page {RunId: run.RunId})
                REMOVE p.HasSearchPerformanceRow, p.LastObservedImpressionDate, p.Clicks, p.Impressions, p.Ctr, p.AvgPosition,
                       p.CoverageState, p.IndexVerdict, p.GoogleCanonical, p.LastCrawlTime,
                       p.InspectedAt, p.GoogleCrawledAs, p.GooglePageFetchState
            }
            CALL {
                WITH run
                UNWIND $pages AS row
                MERGE (p:Page {RunId: run.RunId, Url: row.Url})
                SET p += row
            }
            CALL {
                WITH run
                UNWIND $queries AS row
                MERGE (p:Page {RunId: run.RunId, Url: row.Page})
                MERGE (q:Query {RunId: run.RunId, Text: row.Query})
                CREATE (q)-[r:RANKS]->(p)
                SET r.Clicks = row.Clicks, r.Impressions = row.Impressions, r.Ctr = row.Ctr, r.Position = row.Position
            }
            """).WithParams(new { scope.RunId, scope.Site, scope.Environment, scope.CrawledAt }).WithParams(new { pages, queries })
            .Return<long>("count(run)").ResultsAsync;
        if (count.Single() != 1) throw new InvalidOperationException("No matching completed Neo4j crawl.");
    }

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}
