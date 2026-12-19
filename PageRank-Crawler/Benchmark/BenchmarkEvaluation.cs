using PageRank_Crawler.Analysis;

namespace PageRank_Crawler.Benchmark;

internal sealed record Review(string From, string To, string Decision);
internal sealed record Outcome(string From, string To, string Crawl, string? Editor, bool Provisional);
internal sealed record Interval(double Lower, double Upper);
internal sealed record Metric(string Model, int K, int Returned, int Unknown, int Observed, int Added,
    double? PrecisionAtK, double? ObservedRate, Interval? ObservedWilson95, double? TargetCoverage,
    int EditorAccepted, int? EditorFalsePositives, double? Stability);
internal sealed record Evaluation(string Split, SnapshotId Earlier, SnapshotId Later,
    int EligibleAdds, int Candidates, int Targets, bool Preview, string? Compromised, string[] Blockers,
    Ranking[] Rankings, Outcome[] Outcomes, Metric[] Metrics);

internal static class BenchmarkEvaluation
{
    internal static Evaluation Score(string split, BenchmarkSnapshot earlier, LinkRankings fitted,
        BenchmarkSnapshot later, string? compromised, Review[] reviews, Evaluation? previous)
    {
        var pool = fitted.Orders.Single(r => r.Model == LinkRankings.Baseline).Rows;
        var targets = pool.Select(p => p.To).Distinct().Count();
        var after = new SimulationGraph(later.Run);
        var eligible = after.Graph.Pages.Select(p => p.Url).ToHashSet();
        var placements = TopicGraph.Build(later.Run, editorial: true).Links
            .ToDictionary(l => (l.From, l.To), l => l.Count);
        var decisions = new Dictionary<(string, string), string>();
        foreach (var review in reviews)
            if (review?.Decision is not ("accept" or "reject") ||
                !pool.Any(p => p.From == review.From && p.To == review.To) ||
                !decisions.TryAdd((review.From, review.To), review.Decision))
                throw new InvalidDataException("Each review must accept or reject one unique earlier candidate.");

        var outcomes = pool.Select(p => new Outcome(p.From, p.To, Observe(p),
            decisions.GetValueOrDefault((p.From, p.To)),
            earlier.UnverifiedLimit.Contains(p.From) || later.UnverifiedLimit.Contains(p.From))).ToArray();
        var byPair = outcomes.ToDictionary(o => (o.From, o.To));
        var metrics = fitted.Orders.SelectMany(r => new[] { At(r, 10), At(r, 25) }).ToArray();

        var blockers = new List<string>();
        if (compromised != null) blockers.Add("Compromised interval");
        if (later.Id.CrawledAt - earlier.Id.CrawledAt < TimeSpan.FromDays(7)) blockers.Add("Less than seven days");
        if (fitted.Truncated) blockers.Add("Candidate discovery truncated");
        if (earlier.Id.Limits != later.Id.Limits) blockers.Add("Changed crawl limits");
        if (fitted.Preview || after.Graph.Preview) blockers.Add("Noindex preview");
        if (pool.Length < 25) blockers.Add("Fewer than 25 suggestions");
        if (outcomes.Any(o => o.Provisional)) blockers.Add("Provisional observations — link extraction limit status missing");
        if (outcomes.Any(o => o.Crawl == "unknown")) blockers.Add("Incomplete observations");
        if (outcomes.All(o => o.Crawl != "added")) blockers.Add("No observed additions among suggestions");
        return new(split, earlier.Id, later.Id, fitted.EligibleAdds, pool.Length, targets, fitted.Preview,
            compromised, blockers.ToArray(), fitted.Orders, outcomes, metrics);

        string Observe(Prediction p)
        {
            if (fitted.Preview != after.Graph.Preview || !after.Sources.Contains(p.From) || !eligible.Contains(p.To) ||
                earlier.Incomplete.Contains(p.From) || later.Incomplete.Contains(p.From))
                return "unknown";
            if (!placements.TryGetValue((p.From, p.To), out var count)) return "not-seen";
            // Aggregation retains the strongest region and any followed placement
            // independently. Only a single anchor proves the two belong together.
            return count == 1 ? "added" : "unknown";
        }

        Metric At(Ranking ranking, int k)
        {
            // Freeze the prefix before joining observations. Never fill a
            // missing result with a lower-ranked, more observable suggestion.
            var top = ranking.Rows.Take(k).Select(p => byPair[(p.From, p.To)]).ToArray();
            var observed = top.Count(o => o.Crawl != "unknown");
            var added = top.Count(o => o.Crawl == "added");
            var covered = top.Select(o => o.To).Distinct().Count();
            double? stability = null;
            if (previous != null)
            {
                var prior = previous.Rankings.Single(r => r.Model == ranking.Model)
                    .Rows.Take(k).Select(p => (p.From, p.To)).ToHashSet();
                var common = top.Count(o => prior.Contains((o.From, o.To)));
                if (prior.Count + top.Length > 0) stability = (double)common / (prior.Count + top.Length - common);
            }
            return new(ranking.Model, k, top.Length, top.Length - observed, observed, added,
                observed == k ? (double)added / k : null, observed > 0 ? (double)added / observed : null,
                Wilson(added, observed), targets > 0 ? (double)covered / targets : null,
                top.Count(o => o.Editor == "accept"), top.Any(o => o.Editor != null)
                    ? top.Count(o => o.Editor == "reject") : null, stability);
        }
    }

    private static Interval? Wilson(int hits, int count)
    {
        if (count == 0) return null;
        const double z = 1.96;
        var p = (double)hits / count;
        var denominator = 1 + z * z / count;
        var center = p + z * z / (2 * count);
        var radius = z * Math.Sqrt((p * (1 - p) + z * z / (4 * count)) / count);
        return new(Math.Max(0, (center - radius) / denominator), Math.Min(1, (center + radius) / denominator));
    }
}

internal sealed record Comparison(string Model, string Split, int K, int Windows, int DistinctAdditions,
    double? GainPercentagePoints, bool CoveragePreserved, bool Sufficient, bool MeetsThreshold)
{
    internal static Comparison Compare(Evaluation[] pairs, string model, string split, int k)
    {
        var windows = pairs.Where(p => p.Split == split).ToArray();
        var additions = windows.SelectMany(w => w.Outcomes).Where(o => o.Crawl == "added")
            .Select(o => (o.From, o.To)).Distinct().Count();
        var scores = windows.Select(w => (
            Baseline: w.Metrics.Single(m => m.K == k && m.Model == LinkRankings.Baseline),
            Challenger: w.Metrics.Single(m => m.K == k && m.Model == model))).ToArray();
        var complete = scores.Length > 0 && scores.All(s =>
            s.Baseline.PrecisionAtK != null && s.Challenger.PrecisionAtK != null);
        var gain = scores.Sum(s => s.Challenger.Added - s.Baseline.Added);
        var coverage = scores.Length > 0 && scores.All(s => s.Challenger.TargetCoverage >= s.Baseline.TargetCoverage);
        var sufficient = complete && windows.Length >= 2 && additions >= 5 && windows.All(w => w.Blockers.Length == 0);
        return new(model, split, k, scores.Length, additions,
            complete ? 100d * gain / (scores.Length * k) : null, coverage, sufficient,
            sufficient && coverage && 100 * gain >= 5 * scores.Length * k);
    }
}
