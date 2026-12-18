using Neo4jClient;
using Neo4jClient.Cypher;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Graph;

public sealed class Neo4jGraphStore : IAsyncDisposable
{
    private readonly BoltGraphClient _client;

    public bool RawPageRankComputed { get; private set; }

    private Neo4jGraphStore(BoltGraphClient client)
    {
        _client = client;
    }

    public static async Task<Neo4jGraphStore> ConnectAsync(Neo4jConfig config, CancellationToken cancellationToken)
    {
        var client = new BoltGraphClient(new Uri(config.Uri), config.User, config.Password);
        await client.ConnectAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Neo4jGraphStore(client);
    }

    public async Task ReplaceAsync(RunSnapshot snapshot, IReadOnlyCollection<string> keywords, CancellationToken cancellationToken)
    {
        await _client.Cypher.Match("(n)").DetachDelete("n").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await _client.Cypher.Create("INDEX page_url IF NOT EXISTS FOR (p:Page) ON (p.Url)").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await _client.Cypher.Create("INDEX keyword_keyword IF NOT EXISTS FOR (k:Keyword) ON (k.Keyword)").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await _client.Cypher.Create("INDEX external_url IF NOT EXISTS FOR (e:External) ON (e.Url)").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await _client.Cypher.Create("INDEX query_text IF NOT EXISTS FOR (q:Query) ON (q.Text)").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);

        var pageRows = snapshot.Pages.Select(page => new
        {
            page.Url,
            page.FinalUrl,
            page.StatusCode,
            page.Depth,
            page.ClickDepth,
            page.InSitemap,
            page.RobotsAllowed,
            page.Indexable,
            page.IndexableReason,
            page.IndexableTarget,
            page.PageRank,
            page.IndexablePageRank,
            page.InboundLinks,
            page.OutboundLinks,
            page.Title,
            page.MetaDescription,
            page.H1,
            page.Canonical,
            page.MetaRobots,
            page.XRobotsTag,
            page.WordCount,
            page.RawWordCount,
            page.RenderedOnlyLinks,
            JsonLdTypes = page.JsonLdTypes,
            page.LayoutDuration,
            page.ScriptDuration,
            page.TaskDuration,
            page.JsHeapUsedSize,
            page.JsHeapTotalSize,
            page.Nodes,
            page.JsEventListeners,
            page.Error
        }).ToList();

        foreach (var chunk in pageRows.Chunk(200))
        {
            await _client.Cypher
                .Unwind(chunk, "row")
                .Merge("(p:Page {Url: row.Url})")
                .Set(@"p.FinalUrl = row.FinalUrl, p.StatusCode = row.StatusCode, p.Depth = row.Depth, p.ClickDepth = row.ClickDepth,
                    p.InSitemap = row.InSitemap, p.RobotsAllowed = row.RobotsAllowed, p.Indexable = row.Indexable,
                    p.IndexableReason = row.IndexableReason, p.IndexableTarget = row.IndexableTarget,
                    p.PageRank = row.PageRank, p.IndexablePageRank = row.IndexablePageRank,
                    p.InboundLinks = row.InboundLinks, p.OutboundLinks = row.OutboundLinks,
                    p.Title = row.Title, p.MetaDescription = row.MetaDescription, p.H1 = row.H1,
                    p.Canonical = row.Canonical, p.MetaRobots = row.MetaRobots, p.XRobotsTag = row.XRobotsTag,
                    p.WordCount = row.WordCount, p.RawWordCount = row.RawWordCount, p.RenderedOnlyLinks = row.RenderedOnlyLinks,
                    p.JsonLdTypes = row.JsonLdTypes, p.LayoutDuration = row.LayoutDuration, p.ScriptDuration = row.ScriptDuration,
                    p.TaskDuration = row.TaskDuration, p.JsHeapUsedSize = row.JsHeapUsedSize, p.JsHeapTotalSize = row.JsHeapTotalSize,
                    p.Nodes = row.Nodes, p.JsEventListeners = row.JsEventListeners, p.Error = row.Error")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var internalLinks = snapshot.Links.Where(link => !link.External).Select(LinkRow).ToList();
        var externalLinks = snapshot.Links.Where(link => link.External).Select(LinkRow).ToList();
        await WriteLinksAsync(internalLinks, "Page", cancellationToken).ConfigureAwait(false);
        await WriteLinksAsync(externalLinks, "External", cancellationToken).ConfigureAwait(false);

        var hops = snapshot.Pages.SelectMany(page => page.Redirects)
            .GroupBy(hop => hop.From + " " + hop.To, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        foreach (var chunk in hops.Chunk(200))
        {
            await _client.Cypher
                .Unwind(chunk, "hop")
                .Merge("(a:Page {Url: hop.From})")
                .Merge("(b:Page {Url: hop.To})")
                .Merge("(a)-[r:REDIRECTS_TO]->(b)")
                .Set("r.StatusCode = hop.StatusCode")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var canonicals = snapshot.Pages
            .Where(page => page.Canonical.Length > 0 && !page.Canonical.Equals(page.Url, StringComparison.Ordinal))
            .Select(page => new { page.Url, page.Canonical })
            .ToList();
        foreach (var chunk in canonicals.Chunk(200))
        {
            await _client.Cypher
                .Unwind(chunk, "row")
                .Match("(a:Page {Url: row.Url})")
                .Merge("(b:Page {Url: row.Canonical})")
                .Merge("(a)-[:CANONICAL_TO]->(b)")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var keywordRows = keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).Distinct().ToList();
        foreach (var chunk in keywordRows.Chunk(500))
        {
            await _client.Cypher
                .Unwind(chunk, "word")
                .Merge("(k:Keyword {Keyword: word})")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var chunk in snapshot.KeywordHits.Chunk(300))
        {
            await _client.Cypher
                .Unwind(chunk, "hit")
                .Match("(p:Page {Url: hit.Url})")
                .Match("(k:Keyword {Keyword: hit.Keyword})")
                .Merge("(p)-[r:TARGETS]->(k)")
                .Set(@"r.Score = hit.Score, r.TitleHits = hit.TitleHits, r.H1Hits = hit.H1Hits, r.HeadingHits = hit.HeadingHits,
                    r.UrlHits = hit.UrlHits, r.MetaHits = hit.MetaHits, r.ImgAltHits = hit.ImgAltHits,
                    r.BodyCount = hit.BodyCount, r.AnchorHits = hit.AnchorHits")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<Dictionary<string, (double PageRank, double IndexablePageRank)>> RunPageRankAsync(CancellationToken cancellationToken)
    {
        await TryDropAsync("pagerank", cancellationToken).ConfigureAwait(false);
        await TryDropAsync("indexableRank", cancellationToken).ConfigureAwait(false);
        await TryDropAsync("communities", cancellationToken).ConfigureAwait(false);

        var linkCount = (await _client.Cypher.Match("()-[l:LINKS]->()").Return<long>("count(l)").ResultsAsync.WaitAsync(cancellationToken).ConfigureAwait(false)).Single();
        RawPageRankComputed = linkCount > 0;
        if (RawPageRankComputed)
        {
            await _client.Cypher.Call("gds.graph.project('pagerank', 'Page', 'LINKS')").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            await _client.Cypher.Call("gds.pageRank.write('pagerank', { maxIterations: 20, dampingFactor: 0.85, writeProperty: 'PageRank' })")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            await TryDropAsync("pagerank", cancellationToken).ConfigureAwait(false);

            try
            {
                await _client.Cypher.Call("gds.graph.project('communities', 'Page', 'LINKS')").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                await _client.Cypher.Call("gds.louvain.write('communities', { writeProperty: 'Community' })").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                await TryDropAsync("communities", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await TryDropAsync("communities", cancellationToken).ConfigureAwait(false);
            }
        }

        var indexableCount = (await _client.Cypher.Match("(p:Page)").Where("p.Indexable = true").Return<long>("count(p)").ResultsAsync.WaitAsync(cancellationToken).ConfigureAwait(false)).Single();
        if (indexableCount > 0)
        {
            const string nodeQuery = "MATCH (p:Page) WHERE p.Indexable = true RETURN id(p) AS id";
            const string relQuery = """
                MATCH (a:Page)-[r:LINKS]->(b:Page)
                WHERE a.Indexable = true AND coalesce(r.Nofollow, false) = false
                MATCH (target:Page {Url: coalesce(b.IndexableTarget, b.Url)})
                WHERE target.Indexable = true AND id(a) <> id(target)
                WITH id(a) AS source, id(target) AS target, sum(coalesce(r.Weight, 1.0)) AS weight
                RETURN source, target, weight
                """;
            await _client.Cypher
                .Call("gds.graph.project.cypher('indexableRank', $nodeQuery, $relQuery, {validateRelationships: false})")
                .WithParams(new { nodeQuery, relQuery })
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            await _client.Cypher
                .Call("gds.pageRank.write('indexableRank', { maxIterations: 20, dampingFactor: 0.85, relationshipWeightProperty: 'weight', writeProperty: 'IndexablePageRank' })")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            await TryDropAsync("indexableRank", cancellationToken).ConfigureAwait(false);
        }

        var rows = await _client.Cypher
            .Match("(p:Page)")
            .Return(() => new ScoreRow
            {
                Url = Return.As<string>("p.Url"),
                PageRank = Return.As<double>("coalesce(p.PageRank, 0.0)"),
                IndexablePageRank = Return.As<double>("coalesce(p.IndexablePageRank, 0.0)")
            })
            .ResultsAsync.WaitAsync(cancellationToken).ConfigureAwait(false);

        return rows.Where(row => !string.IsNullOrEmpty(row.Url)).ToDictionary(row => row.Url, row => (row.PageRank, row.IndexablePageRank), StringComparer.Ordinal);
    }

    public async Task UpdateGscAsync(RunSnapshot snapshot, CancellationToken cancellationToken)
    {
        var pages = snapshot.Pages.Where(page => page.Impressions > 0 || page.Clicks > 0 || page.CoverageState.Length > 0).Select(page => new
        {
            page.Url,
            page.Clicks,
            page.Impressions,
            page.Ctr,
            page.AvgPosition,
            page.CoverageState,
            page.IndexVerdict,
            page.GoogleCanonical,
            page.LastCrawlTime
        }).ToList();

        foreach (var chunk in pages.Chunk(200))
        {
            await _client.Cypher
                .Unwind(chunk, "row")
                .Merge("(p:Page {Url: row.Url})")
                .Set(@"p.Clicks = row.Clicks, p.Impressions = row.Impressions, p.Ctr = row.Ctr, p.AvgPosition = row.AvgPosition,
                    p.CoverageState = row.CoverageState, p.IndexVerdict = row.IndexVerdict,
                    p.GoogleCanonical = row.GoogleCanonical, p.LastCrawlTime = row.LastCrawlTime")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var chunk in snapshot.Queries.Where(query => query.Page.Length > 0).Chunk(300))
        {
            await _client.Cypher
                .Unwind(chunk, "row")
                .Merge("(q:Query {Text: row.Query})")
                .Merge("(p:Page {Url: row.Page})")
                .Merge("(q)-[r:RANKS]->(p)")
                .Set("r.Clicks = row.Clicks, r.Impressions = row.Impressions, r.Ctr = row.Ctr, r.Position = row.Position")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task WriteLinksAsync(IReadOnlyList<LinkWriteRow> links, string label, CancellationToken cancellationToken)
    {
        foreach (var chunk in links.Chunk(200))
        {
            await _client.Cypher
                .Unwind(chunk, "row")
                .Match("(a:Page {Url: row.From})")
                .Merge($"(b:{label} {{Url: row.To}})")
                .Merge("(a)-[r:LINKS]->(b)")
                .Set("r.AnchorText = row.AnchorText, r.Nofollow = row.Nofollow, r.Region = row.Region, r.InRawHtml = row.InRawHtml, r.Count = row.Count, r.Weight = row.Weight")
                .ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static LinkWriteRow LinkRow(SnapshotLink link) => new()
    {
        From = link.From,
        To = link.To,
        AnchorText = link.AnchorText,
        Nofollow = link.Nofollow,
        Region = link.Region,
        InRawHtml = link.InRawHtml,
        Count = link.Count,
        Weight = link.Weight
    };

    private sealed class LinkWriteRow
    {
        public string From { get; set; } = "";

        public string To { get; set; } = "";

        public string AnchorText { get; set; } = "";

        public bool Nofollow { get; set; }

        public string Region { get; set; } = "";

        public bool InRawHtml { get; set; }

        public int Count { get; set; }

        public double Weight { get; set; }
    }

    private async Task TryDropAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await _client.Cypher.Call($"gds.graph.drop('{name}')").ExecuteWithoutResultsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The projection is absent on a clean database.
        }
    }

    private sealed class ScoreRow
    {
        public string Url { get; set; } = "";

        public double PageRank { get; set; }

        public double IndexablePageRank { get; set; }
    }
}
