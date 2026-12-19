using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Analysis;

internal sealed record LinkEffect(LinkCandidate Candidate, int Step, string Scenario, double Before,
    double After, double? WeightedBefore, double? WeightedAfter, double Marginal, int? DepthBefore, int? DepthAfter,
    int Reached, int Disconnected, int Shorter, int Longer, double Loss, int LosingPages, string LargestLoser,
    double LargestLoss, double? CohesionBefore, double? CohesionAfter);

internal sealed record AuthoritySimulation(SimulationGraph Graph, LinkCandidates Candidates, int Window,
    List<LinkEffect> Effects)
{
    internal static AuthoritySimulation Build(RunSnapshot run, SearchInputs inputs)
    {
        var graph = new SimulationGraph(run);
        var candidates = LinkSuggester.Candidates(run, inputs, graph);
        var weights = candidates.Weights;
        var before = graph.Before;
        var size = graph.Graph.Links.Length + graph.Graph.Pages.Length;
        var window = Math.Clamp(100_000 / Math.Max(1, size), 1, 50);
        var effects = new List<LinkEffect>();
        Simulate(candidates.Adds);
        Simulate(candidates.Removes);
        return new(graph, candidates, window, effects);

        void Simulate(List<LinkCandidate> shortlist)
        {
            var pending = new List<LinkCandidate>(shortlist);
            var current = before;
            var selected = new List<LinkEdit>();
            var individual = new Dictionary<LinkEdit, LinkState>();
            foreach (var entry in pending)
            {
                var state = graph.Evaluate([entry.Edit]);
                individual[entry.Edit] = state;
                effects.Add(Compare(entry, "Single", 1, state, Benefit(entry.Edit, state)));
            }
            while (pending.Count > 0)
            {
                // Windows limit dense graph cost. Re-evaluate after every choice, including
                // decreases at other preferred pages. Keep editorial order on numerical ties.
                LinkCandidate? best = null;
                LinkState? next = null;
                var gain = double.NegativeInfinity;
                foreach (var entry in pending.Take(window))
                {
                    var trial = selected.Count == 0 ? individual[entry.Edit] : graph.Evaluate(selected.Append(entry.Edit));
                    var change = Benefit(entry.Edit, trial);
                    if (change <= gain + 1e-14) continue;
                    best = entry;
                    next = trial;
                    gain = change;
                }
                selected.Add(best!.Edit);
                pending.Remove(best);
                current = next!;
                var checkpoint = selected.Count is 10 or 25 or 50;
                effects.Add(Compare(best, checkpoint ? "Portfolio" : "Cumulative", selected.Count, current, gain));
            }

            double Benefit(LinkEdit edit, LinkState trial) => weights.Count == 0
                ? trial.Rank[edit.To] - current.Rank[edit.To]
                : trial.Weighted(weights) - current.Weighted(weights);
        }

        LinkEffect Compare(LinkCandidate entry, string scenario, int step, LinkState after, double marginal)
        {
            var target = entry.Edit.To;
            var losses = 0;
            double loss = 0, largest = 0;
            var loser = "";
            int reached = 0, disconnected = 0, shorter = 0, longer = 0;
            foreach (var (url, rank) in before.Rank)
            {
                var delta = after.Rank[url] - rank;
                if (delta < -1e-14)
                {
                    loss += delta;
                    losses++;
                    if (delta < largest)
                    {
                        largest = delta;
                        loser = url;
                    }
                }
                var was = before.Depth.TryGetValue(url, out var prior);
                var now = after.Depth.TryGetValue(url, out var current);
                if (!was && now) reached++;
                if (was && !now) disconnected++;
                if (was && now && current < prior) shorter++;
                if (was && now && current > prior) longer++;
            }
            return new(entry, step, scenario, before.Rank[target], after.Rank[target],
                weights.Count == 0 ? null : before.Weighted(weights), weights.Count == 0 ? null : after.Weighted(weights),
                marginal, before.Depth.TryGetValue(target, out var from) ? from : null,
                after.Depth.TryGetValue(target, out var to) ? to : null, reached, disconnected, shorter, longer,
                loss, losses, loser, largest, before.Cohesion, after.Cohesion);
        }
    }
}
