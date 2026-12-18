namespace PageRank_Crawler.Analysis;

/// <summary>Resolution 1. Input pages and links are in ordinal URL order, including on replay.</summary>
internal static class WeightedLouvain
{
    public static Dictionary<string, int> Partition(TopicGraph graph)
    {
        var nodes = graph.Pages.Select((p, i) => (p.Url, i)).ToDictionary(p => p.Url, p => p.i, StringComparer.Ordinal);
        if (graph.Links.Length == 0) return nodes;
        var max = graph.Links.Max(link => link.Weight);
        var count = nodes.Count;
        for (var level = 0; level < 20; level++)
        {
            // Reproject through the current partition. Reciprocal arcs add. Internal arcs
            // become loops of twice their weight so contraction preserves every degree.
            var adjacency = new Dictionary<int, double>[count];
            for (var i = 0; i < count; i++) adjacency[i] = [];
            foreach (var link in graph.Links)
            {
                var from = nodes[link.From];
                var to = nodes[link.To];
                var weight = link.Weight / max;
                adjacency[from][to] = adjacency[from].GetValueOrDefault(to) + weight;
                adjacency[to][from] = adjacency[to].GetValueOrDefault(from) + weight;
            }
            var partition = Move(adjacency);
            var compact = new Dictionary<int, int>();
            foreach (var page in graph.Pages)
            {
                var group = partition[nodes[page.Url]];
                compact.TryAdd(group, compact.Count);
                nodes[page.Url] = compact[group];
            }
            if (compact.Count == count) break;
            count = compact.Count;
        }
        return nodes;
    }

    private static int[] Move(Dictionary<int, double>[] adjacency)
    {
        var degree = adjacency.Select(row => row.Values.Sum()).ToArray();
        var total = degree.Sum();
        var volume = degree.ToArray();
        var group = Enumerable.Range(0, degree.Length).ToArray();
        var size = Enumerable.Repeat(1, degree.Length).ToArray();
        var empty = new Stack<int>();
        var weights = new Dictionary<int, double>();
        for (var sweep = 0; sweep < 50; sweep++)
        {
            var changed = false;
            for (var i = 0; i < degree.Length; i++)
            {
                if (degree[i] == 0) continue;
                weights.Clear();
                foreach (var (other, weight) in adjacency[i])
                {
                    if (other == i) continue;
                    var neighbor = group[other];
                    weights[neighbor] = weights.GetValueOrDefault(neighbor) + weight;
                }
                var current = group[i];
                volume[current] -= degree[i];
                // Compare insertion gains after removal. The loop term is constant
                // for all destinations. Prefer staying put on a tie.
                var fraction = degree[i] / total;
                var best = current;
                var highest = weights.GetValueOrDefault(current) - fraction * volume[current];
                var tolerance = 1e-12 * degree[i];
                if (highest < -tolerance && size[current] > 1)
                {
                    best = empty.Peek();
                    highest = 0;
                }
                foreach (var (candidate, weight) in weights)
                {
                    var gain = weight - fraction * volume[candidate];
                    if (gain <= highest + tolerance) continue;
                    best = candidate;
                    highest = gain;
                }
                if (best != current)
                {
                    if (size[best]++ == 0) empty.Pop();
                    if (--size[current] == 0)
                    {
                        volume[current] = 0;
                        empty.Push(current);
                    }
                    group[i] = best;
                    changed = true;
                }
                volume[best] += degree[i];
            }
            if (!changed) break;
        }
        return group;
    }
}
