namespace PageRank_Crawler.Analysis;

// Iterative low-link traversal. Weak connectivity suggests cuts but cannot prove
// directed impact. A link pointing back toward the start may look like a bridge.
internal sealed class RouteCuts
{
    public int[] Component { get; }
    public HashSet<int> Articulations { get; } = [];
    public HashSet<(int, int)> Bridges { get; } = [];

    public RouteCuts(RouteGraph graph)
    {
        int n = graph.Pages.Length;
        Component = new int[n];
        var neighbors = Enumerable.Range(0, n).Select(_ => new HashSet<int>()).ToArray();
        foreach (var pair in graph.Out.SelectMany(row => row))
        {
            neighbors[pair.From].Add(pair.To);
            neighbors[pair.To].Add(pair.From);
        }
        var adjacent = neighbors.Select(set => set.Order().ToArray()).ToArray();
        var parent = Enumerable.Repeat(-1, n).ToArray();
        var time = new int[n];
        var low = new int[n];
        var next = new int[n];
        var stack = new Stack<int>();
        var clock = 0;
        for (var root = 0; root < n; root++)
        {
            if (time[root] != 0) continue;
            var children = 0;
            stack.Push(root);
            while (stack.TryPeek(out var v))
            {
                if (time[v] == 0)
                {
                    Component[v] = root;
                    low[v] = time[v] = ++clock;
                }
                if (next[v] < adjacent[v].Length)
                {
                    var w = adjacent[v][next[v]++];
                    if (time[w] == 0)
                    {
                        if (v == root) children++;
                        parent[w] = v;
                        stack.Push(w);
                    }
                    else if (w != parent[v]) low[v] = Math.Min(low[v], time[w]);
                    continue;
                }
                stack.Pop();
                var p = parent[v];
                if (p < 0) continue;
                low[p] = Math.Min(low[p], low[v]);
                if (low[v] > time[p]) Bridges.Add((Math.Min(p, v), Math.Max(p, v)));
                if (p != root && low[v] >= time[p]) Articulations.Add(p);
            }
            if (children > 1) Articulations.Add(root);
        }
    }

    public bool Bridge(int a, int b) => Bridges.Contains((Math.Min(a, b), Math.Max(a, b)));

    // Directed unweighted Brandes. Store path counts in log space to avoid
    // overflow on deep graphs with many equally short routes.
    internal static double[] Betweenness(RouteGraph graph, int samples)
    {
        var n = graph.Pages.Length;
        var scores = new double[n];
        var queue = new int[n];
        var distance = new int[n];
        var counts = new double[n];
        var dependency = new double[n];
        for (int s = 0; s < samples; s++)
        {
            var source = (int)((long)s * n / samples);
            Array.Fill(distance, -1);
            Array.Clear(dependency);
            queue[0] = source;
            distance[source] = 0;
            counts[source] = 0;
            int size = 1;
            for (int i = 0; i < size; i++)
            {
                var v = queue[i];
                foreach (var step in graph.Out[v])
                {
                    var w = step.To;
                    if (distance[w] < 0)
                    {
                        distance[w] = distance[v] + 1;
                        counts[w] = counts[v];
                        queue[size++] = w;
                    }
                    else if (distance[w] == distance[v] + 1)
                        counts[w] = Math.Max(counts[v], counts[w]) + Math.Log(1 + Math.Exp(-Math.Abs(counts[v] - counts[w])));
                }
            }
            for (int i = size - 1; i > 0; i--)
            {
                var v = queue[i];
                foreach (var step in graph.Out[v])
                    if (distance[step.To] == distance[v] + 1)
                        dependency[v] += Math.Exp(counts[v] - counts[step.To]) * (1 + dependency[step.To]);
                scores[v] += dependency[v];
            }
        }
        return scores;
    }
}
