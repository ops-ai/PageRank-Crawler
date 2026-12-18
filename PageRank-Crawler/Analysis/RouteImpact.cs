namespace PageRank_Crawler.Analysis;

internal sealed record RouteImpact(string Kind, int Node, RouteGraph.Step? Link, int? Lost, int? LostTargets,
    int Witness, string Before, string After, string TargetExamples, string Action);

internal sealed class RouteAudit
{
    public RouteCuts Cuts { get; }
    public int Samples { get; }
    public double[] Scores { get; }
    public int[] Rank { get; }
    public int Candidates { get; }
    public List<RouteImpact> Impacts { get; } = [];

    public RouteAudit(RouteGraph graph, Dictionary<int, string> targets)
    {
        Cuts = new(graph);
        var n = graph.Pages.Length;
        var work = Math.Max(1L, n + graph.Out.Sum(row => (long)row.Length));
        Samples = Math.Min(n, (int)Math.Clamp(12_000_000 / work, 1, 128));
        Scores = RouteCuts.Betweenness(graph, Samples);
        Rank = new int[n];
        int place = 0, rank = 0;
        double previous = -1;
        foreach (var v in Enumerable.Range(0, n).Where(i => Scores[i] > 0).OrderByDescending(i => Scores[i]))
        {
            place++;
            if (Scores[v] != previous) rank = place;
            previous = Scores[v];
            Rank[v] = rank;
        }

        // A loss must cut the original shortest-path tree. Count downstream
        // targets and pages there for prioritization only, never as impact.
        var size = new int[n];
        var goals = new int[n];
        var end = new int[n];
        var home = graph.Home;
        for (int i = home.Order.Count - 1; i >= 0; i--)
        {
            var v = home.Order[i];
            size[v]++;
            if (targets.ContainsKey(v)) goals[v]++;
            if (home.Previous[v] is not { } edge) continue;
            size[edge.From] += size[v];
            goals[edge.From] += goals[v];
        }
        // Preorder intervals make it cheap to identify the precise subtree
        // affected by a removal, including when a backup route survives.
        var children = home.Previous.OfType<RouteGraph.Step>().ToLookup(step => step.From);
        var order = new List<int>();
        var stack = new Stack<int>();
        if (graph.Root >= 0) stack.Push(graph.Root);
        while (stack.TryPop(out var v))
        {
            end[v] = order.Count + size[v];
            order.Add(v);
            foreach (var child in children[v]) stack.Push(child.To);
        }

        var choices = new List<(string Kind, int Node, RouteGraph.Step? Edge, bool Cut)>();
        for (int v = 0; v < n; v++)
        {
            var cut = Cuts.Articulations.Contains(v);
            if (cut || size[v] > 1 && v != graph.Root || Rank[v] is > 0 and <= 20)
                choices.Add((cut ? "Articulation" : "Bottleneck check", v, null, cut));
            foreach (var link in graph.Out[v])
            {
                var bridge = Cuts.Bridge(v, link.To);
                if (bridge || home.Previous[link.To] == link)
                    choices.Add((bridge ? "Bridge" : "Route check", link.To, link, bridge));
            }
        }
        Candidates = choices.Count;
        var limit = (int)Math.Clamp(20_000_000 / work, 1, 512);
        foreach (var (kind, node, link, _) in choices
            .OrderByDescending(c => c.Edge == null || home.Previous[c.Node] == c.Edge)
            .ThenByDescending(c => goals[c.Node]).ThenByDescending(c => c.Cut).ThenByDescending(c => size[c.Node])
            .ThenByDescending(c => Scores[c.Node]).Take(limit))
        {
            var removed = link == null ? node : -1;
            var after = graph.Traverse(removed, link);
            // Removing a URL always removes itself. Only count *other* pages.
            var lost = 0;
            var lostTargets = 0;
            var examples = new List<string>();
            var witness = -1;
            var best = -1;
            for (int j = end[node] - size[node]; j < end[node]; j++)
            {
                var page = order[j];
                if (page == removed) continue;
                bool missing = after.Distance[page] < 0;
                bool target = targets.TryGetValue(page, out var evidence);
                if (missing)
                {
                    lost++;
                    if (target)
                    {
                        lostTargets++;
                        if (examples.Count < 3) examples.Add($"{graph.Pages[page].Url} ({evidence})");
                    }
                }
                // Demand a real detour for a link outside the home tree.
                if (link != null && home.Previous[node] != link) continue;
                int priority = (missing ? 4 : 0) + (target ? 2 : 0) + (after.Distance[page] > home.Distance[page] ? 1 : 0);
                if (priority <= best) continue;
                best = priority;
                witness = page;
            }

            bool unknown = graph.Root < 0;
            string action = unknown ? "Capture the crawl start and verify its redirects."
                : removed == graph.Root ? "Protect the start URL. Removing it eliminates the entry point."
                : lost > 0 ? "Keep this route or add a bypass from a reachable hub to the affected page."
                : witness >= 0 ? "Check the surviving route for visibility and extra clicks."
                : "No additional loss from the start. Check local access within the component.";
            Impacts.Add(new(kind, node, link, unknown ? null : lost, unknown ? null : lostTargets, witness,
                graph.Path(witness >= 0 ? witness : node),
                witness < 0 ? "No downstream witness" : graph.Path(witness, after), string.Join("\n", examples), action));
        }
    }
}
