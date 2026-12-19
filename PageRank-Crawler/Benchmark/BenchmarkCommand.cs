using System.Text.Json;
using System.Text.Json.Serialization;

namespace PageRank_Crawler.Benchmark;

internal sealed record BenchmarkReport(string Version, string ManifestSha256, bool Synthetic, Evaluation[] Pairs,
    Comparison[] Comparisons, string[] CandidatesForHumanReview, string Decision, string Policy, string[] Limitations);

internal static class BenchmarkCommand
{
    private sealed record Manifest(Pair[] Pairs, bool Synthetic = false);
    private sealed record Pair(string Split, string Earlier, string Later, string? Compromised = null, Review[]? Reviews = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    internal static void Run(string[] args, CancellationToken cancellationToken)
    {
        if (args is not [var manifest, var output])
            throw new InvalidDataException("Use benchmark <manifest.json> <new-report.json>.");
        var report = Evaluate(manifest, cancellationToken);
        var json = JsonSerializer.SerializeToUtf8Bytes(report, Options);
        cancellationToken.ThrowIfCancellationRequested();
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        file.Write(json);
        Console.WriteLine(report.Decision);
    }

    internal static BenchmarkReport Evaluate(string path, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var bytes = File.ReadAllBytes(path);
        var manifest = JsonSerializer.Deserialize<Manifest>(bytes, Options);
        if (manifest?.Pairs is not { Length: > 0 and <= 100 })
            throw new InvalidDataException("Supply 1–100 snapshot pairs in chronological order per site.");
        var series = new Dictionary<string, Evaluation>();
        var results = new List<Evaluation>();
        foreach (var pair in manifest.Pairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pair?.Split is not ("temporal" or "site") || string.IsNullOrWhiteSpace(pair.Earlier) ||
                string.IsNullOrWhiteSpace(pair.Later) || pair.Compromised?.Trim() == "")
                throw new InvalidDataException("Use temporal or site, earlier and later paths, and explain any compromise.");

            var earlier = BenchmarkSnapshot.Load(Path.GetFullPath(pair.Earlier, folder));
            if (series.TryGetValue(earlier.Domain, out var previous))
            {
                if (previous.Split != pair.Split)
                    throw new InvalidDataException("Reserve disjoint registrable domains for the site holdout.");
                if (previous.Later.CrawledAt > earlier.Id.CrawledAt ||
                    previous.Later.CrawledAt == earlier.Id.CrawledAt && previous.Later.Sha256 != earlier.Id.Sha256)
                    throw new InvalidDataException("Use nonoverlapping windows in order. Reuse the same file at shared boundaries.");
            }

            var fitted = LinkRankings.Fit(earlier.Run);
            cancellationToken.ThrowIfCancellationRequested();
            var later = BenchmarkSnapshot.Load(Path.GetFullPath(pair.Later, folder));
            if (earlier.Id.StartUrl != later.Id.StartUrl || earlier.Id.CrawledAt >= later.Id.CrawledAt)
                throw new InvalidDataException("Require the same start URL and a strictly later crawl.");
            var evaluation = BenchmarkEvaluation.Score(pair.Split, earlier, fitted, later, pair.Compromised,
                pair.Reviews ?? [], previous?.Earlier.StartUrl == earlier.Id.StartUrl ? previous : null);
            results.Add(evaluation);
            series[earlier.Domain] = evaluation;
        }

        var pairs = results.ToArray();
        var comparisons = (from model in new[] { LinkRankings.Embedding, LinkRankings.PredictionModel, LinkRankings.Anomaly }
                           from split in new[] { "temporal", "site" }
                           from k in new[] { 10, 25 }
                           select Comparison.Compare(pairs, model, split, k)).ToArray();
        var candidates = comparisons.GroupBy(c => c.Model)
            .Where(g => !manifest.Synthetic && g.All(c => c.MeetsThreshold)).Select(g => g.Key).ToArray();
        var reason = manifest.Synthetic ? "Synthetic exercise only."
            : comparisons.Any(c => !c.Sufficient) ? "Insufficient evidence."
            : candidates.Length == 0 ? "No method cleared every threshold." : "Quantitative screen only.";
        return new("snapshot-links-v1", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            manifest.Synthetic, pairs, comparisons, candidates,
            $"Keep the phase 4 heuristic. {reason} Human review and explicit approval required before adoption.",
            "Per split require at least two windows and five distinct observed additions. Every window must have " +
            "seven days, at least 25 suggestions, some additions, complete observations and no other blockers. " +
            "Require at least +5 percentage points at both 10 and 25 in both splits with no window losing target coverage.",
            [
                "Earlier local graph only. No GSC weights, external search plan, supervised fitting or cross-site tuning.",
                "A later followed main link is a crawl observation. Absence is not rejection. Only explicit reviews label editor errors.",
                "Content releases, rendering, sampling, changed seeds, redirects and crawl limits can change observed links.",
                "Wilson intervals describe observed rows only. Repeated pages, shared targets and adjacent windows are correlated.",
                "Stability compares earlier top sets over successive windows. Costs include JIT. Challenger costs are incremental.",
                "Organic performance, editorial intent without reviews, ranking and causal SEO impact are unsupported."
            ]);
    }
}
