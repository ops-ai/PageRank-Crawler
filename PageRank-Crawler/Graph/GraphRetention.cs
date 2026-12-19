using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Neo4j.Driver;
using PageRank_Crawler.Configuration;

namespace PageRank_Crawler.Graph;

internal sealed record RetentionRequest(string Site, string Environment, int Keep, string? Approval);
internal sealed record CompletedRun(long Id, string RunId, string CrawledAt, string? SearchUpdatedAt,
    string RawSource, string IndexableSource, string Communities);
internal sealed record RetentionPlan(CompletedRun[] History, HashSet<string> Expired, List<long> Nodes, List<long> Edges, string Hash);

internal static class GraphRetention
{
    internal static CompletedRun[] Order(IReadOnlyList<CompletedRun> runs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            if (!Guid.TryParseExact(run.RunId, "N", out var id) || id == Guid.Empty || id.ToString("N") != run.RunId ||
                !seen.Add(run.RunId) || !DateTime.TryParseExact(run.CrawledAt, "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var date) || date.Kind != DateTimeKind.Utc ||
                date.ToString("O", CultureInfo.InvariantCulture) != run.CrawledAt)
                throw new InvalidDataException("Invalid or ambiguous completed crawl identity.");
        }
        return runs.OrderByDescending(r => r.CrawledAt, StringComparer.Ordinal)
            .ThenByDescending(r => r.RunId, StringComparer.Ordinal).ToArray();
    }

    public static async Task<RetentionPlan> ExecuteAsync(Neo4jConfig config, RetentionRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!config.Enabled || request.Keep < 1 || request.Environment != config.Environment.Trim())
            throw new InvalidOperationException("Invalid Neo4j retention configuration.");
        var apply = request.Approval != null;
        await using var driver = GraphDatabase.Driver(config.Uri, AuthTokens.Basic(config.User, config.Password));
        await using var session = driver.AsyncSession(s => s.WithDefaultAccessMode(apply ? AccessMode.Write : AccessMode.Read));
        // One explicit transaction. Never retry an uncertain commit.
        await using var tx = await session.BeginTransactionAsync();
        var plan = await InspectAsync(tx, config.Uri, request, token);
        if (!apply) return plan;
        if (plan.Hash != request.Approval || plan.Expired.Count == 0)
            throw new InvalidOperationException("Retention plan changed or empty. Preview again.");

        token.ThrowIfCancellationRequested();
        var args = new { nodes = plan.Nodes, edges = plan.Edges, expired = plan.Expired.ToArray() };
        var deletedEdges = await (await tx.RunAsync("""
            MATCH (a)-[e]->(b)
            WHERE id(e) IN $edges AND a.RunId IN $expired AND a.RunId = b.RunId
            DELETE e RETURN count(*) AS deleted
            """, args)).SingleAsync();
        // Plain DELETE also prevents silently removing an unexpected incident edge.
        var deletedNodes = await (await tx.RunAsync("""
            MATCH (n) WHERE id(n) IN $nodes AND n.RunId IN $expired
            DELETE n RETURN count(*) AS deleted
            """, args)).SingleAsync();
        var remains = await (await tx.RunAsync("MATCH (n) WHERE n.RunId IN $expired RETURN count(*) AS remaining", args)).SingleAsync();
        if (deletedEdges["deleted"].As<long>() != plan.Edges.Count || deletedNodes["deleted"].As<long>() != plan.Nodes.Count ||
            remains["remaining"].As<long>() != 0 ||
            !plan.History.Take(request.Keep).SequenceEqual(await HistoryAsync(tx, request, false)))
            throw new InvalidOperationException("Graph changed during retention. Rolling back.");
        token.ThrowIfCancellationRequested();
        await tx.CommitAsync();
        return plan;
    }

    private static async Task<CompletedRun[]> HistoryAsync(IAsyncTransaction tx, RetentionRequest request, bool acquireLocks)
    {
        // Lock complete markers first, in particular against UpdateGscAsync.
        var rows = await tx.RunAsync("""
            MATCH (r:CrawlRun {Site: $Site, Environment: $Environment, Status: 'Complete'})
            WITH r ORDER BY id(r)
            """ + (acquireLocks ? " SET r.RunId = r.RunId WITH r " : " ") + """
            OPTIONAL MATCH (other:CrawlRun {RunId: r.RunId}) WHERE other <> r
            RETURN id(r) AS marker, properties(r) AS props, labels(r) = ['CrawlRun'] AND other IS NULL AS uniqueMarker
            """, new { request.Site, request.Environment });
        // An invalid newer marker must never displace a successful older run.
        return Order(await rows.ToListAsync(r => r["uniqueMarker"] is true
            ? RetentionSchema.Marker(r["marker"].As<long>(), Properties(r), request)
            : throw new InvalidDataException("Ambiguous completion marker in retention scope.")));
    }

    private static async Task<RetentionPlan> InspectAsync(IAsyncTransaction tx, string uri, RetentionRequest request, CancellationToken token)
    {
        var apply = request.Approval != null;
        var history = await HistoryAsync(tx, request, apply);
        var markers = history.Skip(request.Keep).ToDictionary(r => r.RunId);
        var schema = new RetentionSchema(markers);
        var expired = markers.Keys.ToArray();
        var nodes = new List<long>();
        var edges = new List<long>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Include(object value) => digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(value));
        Include(new { version = 2, uri, request.Site, request.Environment, request.Keep, history });
        if (expired.Length > 0)
        {
            // Read properties after taking write locks in apply mode. The preview
            // never executes SET. Include content as well as counts in the review.
            var records = await tx.RunAsync("MATCH (n) WHERE n.RunId IN $expired " +
                (apply ? "SET n.RunId = n.RunId " : "") + """
                RETURN id(n) AS id, labels(n) AS labels, properties(n) AS props
                ORDER BY id
                """, new { expired });
            while (await records.FetchAsync())
            {
                token.ThrowIfCancellationRequested();
                var record = records.Current;
                var id = record["id"].As<long>();
                var labels = record["labels"].As<List<string>>();
                var props = Properties(record);
                if (labels.Count != 1 || !schema.AcceptNode(labels[0], id, props, request))
                    throw new InvalidDataException("Unrecognized node or duplicate identity in expired graph.");
                nodes.Add(id);
                Include(new { id, labels, props });
            }

            records = await tx.RunAsync("MATCH (a)-[e]->(b) WHERE a.RunId IN $expired OR b.RunId IN $expired " +
                (apply ? "SET e.Count = e.Count " : "") + """
                RETURN id(e) AS id, type(e) AS kind, properties(e) AS props,
                       id(a) AS source, id(b) AS target, labels(a)[0] AS src, labels(b)[0] AS dst,
                       a.Url AS url, b.Keyword AS keyword, a.Canonical = b.Url AND a <> b AS canonical,
                       a.RunId = b.RunId AS sameRun ORDER BY id
                """, new { expired });
            while (await records.FetchAsync())
            {
                token.ThrowIfCancellationRequested();
                var record = records.Current;
                var id = record["id"].As<long>();
                var props = Properties(record);
                var kind = (string)record["kind"];
                if (record["sameRun"] is not true || !RetentionSchema.Edge(record, props))
                    throw new InvalidDataException("Foreign relationship touches an expired crawl.");
                edges.Add(id);
                Include(new { id, kind, source = record["source"], target = record["target"], props });
            }
        }
        return new(history, [.. expired], nodes, edges, Convert.ToHexString(digest.GetHashAndReset()));
    }

    private static SortedDictionary<string, object> Properties(IRecord record) =>
        new(record["props"].As<IDictionary<string, object>>(), StringComparer.Ordinal);
}
