using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Benchmark;

internal sealed record Prediction(string From, string To, double Score, string Reason);
internal sealed record Ranking(string Model, Prediction[] Rows, double Milliseconds, long AllocatedBytes);

internal sealed record LinkRankings(Ranking[] Orders, int EligibleAdds, bool Truncated, bool Preview)
{
    internal const string Baseline = "phase4-portfolio-v1";
    internal const string Embedding = "neighborhood-cosine128-v1";
    internal const string PredictionModel = "directed-two-hop-v1";
    internal const string Anomaly = "topic-inbound-deficit-v1";

    // Only the earlier graph is available here. Each method sees the same
    // bounded phase 4 shortlist. Ties retain the workbook order.
    internal static LinkRankings Fit(RunSnapshot earlier)
    {
        var start = Stopwatch.GetTimestamp();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var simulation = AuthoritySimulation.Build(earlier, new SearchInputs());
        var graph = simulation.Graph;
        var rows = simulation.Effects.Where(e => e.Scenario != "Single" && e.Candidate.Edit.Action == "add")
            .Select(e => new Prediction(e.Candidate.Edit.From, e.Candidate.Edit.To, e.Marginal, e.Candidate.Reason))
            .ToArray();
        var baseline = new Ranking(Baseline, rows, Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - bytes);
        var orders = new[]
        {
            baseline,
            Rank(Embedding, NeighborhoodVectors),
            Rank(PredictionModel, TwoHop),
            Rank(Anomaly, InboundDeficit)
        };
        return new(orders, simulation.Candidates.EligibleAdds, simulation.Candidates.Limited, graph.Graph.Preview);

        Ranking Rank(string model, Func<SimulationGraph, Prediction[], Func<Prediction, double>> build)
        {
            var begin = Stopwatch.GetTimestamp();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var score = build(graph, rows);
            var ranked = rows.Select(row => row with { Score = score(row) })
                .OrderByDescending(row => row.Score).ToArray();
            return new(model, ranked, Stopwatch.GetElapsedTime(begin).TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread() - allocated);
        }
    }

    private static IEnumerable<SnapshotLink> MainLinks(SimulationGraph graph) =>
        graph.Graph.Links.Where(l => l.Region == "main");

    // Signed feature hashing of the incident editorial neighbors. Fit at
    // most 100 vectors of length 128. Separate direction via the link ranker.
    private static Func<Prediction, double> NeighborhoodVectors(SimulationGraph graph, Prediction[] rows)
    {
        var vectors = rows.SelectMany(r => new[] { r.From, r.To }).Distinct()
            .ToDictionary(url => url, _ => new double[128]);
        foreach (var link in MainLinks(graph))
        {
            Add(link.From, link.To);
            Add(link.To, link.From);
        }
        foreach (var vector in vectors.Values)
        {
            var norm = Math.Sqrt(Dot(vector, vector));
            if (norm > 0)
                for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        }
        return row => Dot(vectors[row.From], vectors[row.To]);

        void Add(string url, string neighbor)
        {
            if (!vectors.TryGetValue(url, out var vector)) return;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(neighbor));
            vector[hash[0] % vector.Length] += (hash[1] & 1) == 0 ? 1 : -1;
        }

        static double Dot(double[] a, double[] b) => a.Zip(b, (x, y) => x * y).Sum();
    }

    private static Func<Prediction, double> TwoHop(SimulationGraph graph, Prediction[] _)
    {
        var outgoing = MainLinks(graph).ToLookup(l => l.From, l => l.To);
        var incoming = MainLinks(graph).ToLookup(l => l.To, l => l.From);
        return row =>
        {
            var neighbors = outgoing[row.From];
            var via = incoming[row.To].ToHashSet();
            return neighbors.Where(via.Contains).Sum(mid => 1d / outgoing[mid].Count()) /
                Math.Max(1, neighbors.Count());
        };
    }

    private static Func<Prediction, double> InboundDeficit(SimulationGraph graph, Prediction[] _)
    {
        var degree = MainLinks(graph).ToLookup(l => l.To);
        var expected = graph.Graph.Pages.GroupBy(p => graph.Topics[p.Url])
            .ToDictionary(g => g.Key, g => g.Average(p => degree[p.Url].Count()));
        return row =>
        {
            var mean = expected[graph.Topics[row.To]];
            return (mean - degree[row.To].Count()) / (1 + mean);
        };
    }
}
