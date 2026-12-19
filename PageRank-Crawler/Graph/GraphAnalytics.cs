using Neo4jClient;
using Neo4jClient.Cypher;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Graph;

internal sealed record EditorialPages(HashSet<string> Urls, HashSet<string> Sources, bool Preview, bool HasEdges)
{
    public static EditorialPages From(RunSnapshot snapshot)
    {
        var html = snapshot.Pages.Where(p => p.StatusCode == 200 && p.RobotsAllowed && !p.GscOnly && p.Error.Length == 0
            && p.Http?.MediaType?.Split(';')[0].Trim().ToLowerInvariant() is null or "" or "text/html" or "application/xhtml+xml").ToList();
        var preview = !html.Any(p => p.Indexable) && html.Any(p => p.IndexableReason == "noindex");
        var urls = html.Where(p => preview ? p.IndexableReason == "noindex" : p.Indexable)
            .Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var sources = html.Where(p => urls.Contains(p.Url) && !PageExtractor.HasDirective(p.MetaRobots, "nofollow")
            && !PageExtractor.HasDirective(p.XRobotsTag, "nofollow")).Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var hasEdges = snapshot.Links.SelectMany(l => l.ByRegion()).Any(l => !l.External && !l.Nofollow && l.From != l.To
            && l.Region == "main" && l.Weight > 0 && double.IsFinite(l.Weight) && sources.Contains(l.From) && urls.Contains(l.To));
        return new(urls, sources, preview, hasEdges);
    }
}

internal sealed record GraphScores(bool Raw, bool Weighted,
    Dictionary<string, (double PageRank, double IndexablePageRank)> Values);

internal sealed class GraphAnalytics(BoltGraphClient client, string runId)
{
    private const string Nodes = "MATCH (p:Page {RunId: $runId, Captured: true}) ";
    private const string RawLinks = """
        MATCH (a:Page {RunId: $runId, Captured: true})-[:LINKS]->(b:Page {RunId: $runId, Captured: true})
        WHERE a <> b
        RETURN DISTINCT id(a) AS source, id(b) AS target
        """;
    private const string IndexableLinks = """
        MATCH (a:Page {RunId: $runId, Captured: true, Indexable: true})-[r:LINKS]->(b:Page {RunId: $runId})
        WHERE NOT r.Nofollow AND r.RankWeight IS NOT NULL
        WITH a, r, CASE WHEN coalesce(b.IndexableTarget, '') = '' THEN b.Url ELSE b.IndexableTarget END AS url
        MATCH (t:Page {RunId: $runId, Captured: true, Indexable: true, Url: url})
        WHERE a <> t
        RETURN id(a) AS source, id(t) AS target, sum(r.RankWeight) AS weight
        """;
    // Symmetrize after taking a single strongest contextual weight per directed pair.
    private const string EditorialLinks = """
        MATCH (a:Page {RunId: $runId, Editorial: true})-[r:LINKS]-(b:Page {RunId: $runId, Editorial: true})
        WHERE a <> b AND startNode(r).EditorialSource AND NOT r.Nofollow AND r.Region = 'main' AND r.Weight > 0
        WITH a, b, startNode(r) AS origin, max(r.Weight) AS strength
        RETURN id(a) AS source, id(b) AS target, sum(strength) AS weight
        """;

    public async Task<GraphScores> PageRankAsync(RunSnapshot snapshot, CancellationToken token)
    {
        var urls = snapshot.Pages.Where(p => !p.GscOnly).Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var raw = snapshot.Links.Any(l => !l.External && l.From != l.To && urls.Contains(l.From) && urls.Contains(l.To));
        var weighted = RankGraph.IndexableEdges(snapshot).Count > 0;
        if (raw)
            await ProjectAsync("raw", Nodes + "RETURN id(p) AS id", RawLinks,
                "gds.pageRank.write($name, {maxIterations: 20, dampingFactor: 0.85, writeProperty: 'GdsRaw'})", token);
        if (weighted)
            await ProjectAsync("indexable", Nodes + "WHERE p.Indexable RETURN id(p) AS id", IndexableLinks,
                "gds.pageRank.write($name, {maxIterations: 20, dampingFactor: 0.85, relationshipWeightProperty: 'weight', writeProperty: 'GdsWeighted'})", token);

        token.ThrowIfCancellationRequested();
        var rows = await client.Cypher.Match("(p:Page {RunId: $runId, Captured: true})").WithParam("runId", runId)
            .Return(() => new ScoreRow
            {
                Url = Return.As<string>("p.Url"),
                Raw = Return.As<double>("coalesce(p.GdsRaw, -1.0)"),
                Weighted = Return.As<double>("coalesce(p.GdsWeighted, -1.0)")
            }).ResultsAsync;
        return Validate(snapshot, rows, raw, weighted);
    }

    internal sealed class ScoreRow
    {
        public string Url { get; set; } = "";
        public double Raw { get; set; }
        public double Weighted { get; set; }
    }

    internal static GraphScores Validate(RunSnapshot snapshot, IEnumerable<ScoreRow> rows, bool raw, bool weighted)
    {
        var byUrl = rows.ToDictionary(r => r.Url, StringComparer.Ordinal);
        var result = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
        foreach (var p in snapshot.Pages.Where(p => !p.GscOnly))
        {
            if (!byUrl.Remove(p.Url, out var row) ||
                raw && (!double.IsFinite(row.Raw) || row.Raw < 0) ||
                weighted && p.Indexable && (!double.IsFinite(row.Weighted) || row.Weighted < 0))
                throw new InvalidDataException("Incomplete GDS scores.");
            result.Add(p.Url, (raw ? row.Raw : p.PageRank, weighted && p.Indexable ? row.Weighted : p.IndexablePageRank));
        }
        if (byUrl.Count != 0) throw new InvalidDataException("Unexpected GDS scores.");
        return new(raw, weighted, result);
    }

    private sealed class CommunityRow
    {
        public string Url { get; set; } = "";
        public long Community { get; set; }
    }

    public async Task<Dictionary<string, long>> CommunitiesAsync(EditorialPages editorial, CancellationToken token)
    {
        await ProjectAsync("editorial", Nodes + "WHERE p.Editorial RETURN id(p) AS id", EditorialLinks,
            "gds.louvain.write($name, {relationshipWeightProperty: 'weight', writeProperty: 'GdsCommunity', concurrency: 1})", token);
        var rows = await client.Cypher.Match("(p:Page {RunId: $runId, Editorial: true})").WithParam("runId", runId)
            .Where("p.GdsCommunity IS NOT NULL")
            .Return(() => new CommunityRow
            {
                Url = Return.As<string>("p.Url"),
                Community = Return.As<long>("p.GdsCommunity")
            }).ResultsAsync;
        var communities = rows.ToDictionary(r => r.Url, r => r.Community, StringComparer.Ordinal);
        if (!editorial.Urls.SetEquals(communities.Keys))
            throw new InvalidDataException("Incomplete GDS Louvain assignments.");
        return communities;
    }

    private Task ProjectAsync(string purpose, string nodeQuery, string relQuery, string algorithm, CancellationToken token) =>
        WithProjectionAsync($"crawler_{runId}_{purpose}_{Guid.NewGuid():N}",
            name => client.Cypher.Call("gds.graph.project.cypher($name, $nodeQuery, $relQuery, {parameters: {runId: $runId}})")
                .WithParams(new { name, nodeQuery, relQuery, runId }).ExecuteWithoutResultsAsync(),
            name => client.Cypher.Call(algorithm).WithParam("name", name).ExecuteWithoutResultsAsync(),
            name => client.Cypher.Call("gds.graph.drop($name, false)").WithParam("name", name).ExecuteWithoutResultsAsync(), token);

    internal static async Task WithProjectionAsync(string name, Func<string, Task> create, Func<string, Task> compute,
        Func<string, Task> drop, CancellationToken token)
    {
        // Do not abandon a Bolt call on cancellation. A late create could leak
        // a projection, and a late write could race publication or cleanup.
        token.ThrowIfCancellationRequested();
        try
        {
            await create(name);
            token.ThrowIfCancellationRequested();
            await compute(name);
        }
        finally
        {
            await drop(name);
        }
        token.ThrowIfCancellationRequested();
    }
}
