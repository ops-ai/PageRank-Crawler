using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Analysis;

internal readonly record struct LinkEdit(string Action, string From, string To);

internal sealed record LinkState(Dictionary<string, double> Rank, Dictionary<string, int> Depth, double? Cohesion)
{
    public double Weighted(Dictionary<string, double> weights) => weights.Sum(w => w.Value * Rank[w.Key]);
}

// Keep the observed snapshot immutable. Each scenario is a set of changes against the same base.
internal sealed class SimulationGraph
{
    internal TopicGraph Graph { get; }
    internal Dictionary<string, int> Topics { get; }
    internal LinkState Before { get; }
    internal HashSet<string> Sources { get; }
    internal HashSet<(string From, string To)> Existing { get; } = [];
    internal HashSet<(string From, string To)> AliasPairs { get; } = [];
    internal string? Start { get; }

    private readonly string[] urls;
    private readonly HashSet<string> nodes;
    private readonly HashSet<(string From, string To)> pairs;
    private readonly SnapshotLink[] editorial;
    private readonly double scale;

    internal SimulationGraph(RunSnapshot run)
    {
        var pages = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        string Landing(string url)
        {
            if (!pages.TryGetValue(url, out var page) || page.StatusCode is < 300 or >= 400) return url;
            var visited = new HashSet<string>();
            while (pages.TryGetValue(url, out page) && page.StatusCode is >= 300 and < 400 &&
                page.RobotsAllowed && page.Error.Length == 0 && visited.Add(url))
                url = page.FinalUrl;
            return url;
        }

        // Fold actual redirects for navigation, never canonicals. Even excluded placements
        // (including nofollow and canonical aliases) rule out another proposed link.
        var links = new List<SnapshotLink>();
        foreach (var link in run.Links)
        {
            Existing.Add((link.From, link.To));
            if (pages.TryGetValue(link.To, out var target) && target.IndexableTarget.Length > 0)
                Existing.Add((link.From, target.IndexableTarget));
            var to = Landing(link.To);
            if (to == link.To) links.Add(link);
            else
            {
                Existing.Add((link.From, to));
                AliasPairs.Add((link.From, to));
                links.Add(new() { From = link.From, To = to, External = link.External, Nofollow = link.Nofollow,
                    Region = link.Region, Weight = link.Weight, AnchorText = link.AnchorText });
            }
        }
        var observed = TopicGraph.Build(run, editorial: true);
        var local = new RunSnapshot
        {
            Pages = observed.Pages.Where(p => NeighborhoodInputs.Internal(run, p.Url) &&
                (p.Canonical.Length == 0 || p.Canonical == p.Url ||
                 observed.Preview && Uri.TryCreate(p.Canonical, UriKind.Absolute, out var canonical) &&
                 canonical.Scheme is "https" or "http" && canonical.UserInfo.Length == 0 &&
                 canonical.PathAndQuery == new Uri(p.Url).PathAndQuery) &&
                (!p.Indexable || !Directive(p, "noindex"))).ToList(),
            Links = links.OrderByDescending(l => l.Region == "main")
                .ThenBy(l => l.AnchorText, StringComparer.Ordinal).ToList()
        };
        Graph = TopicGraph.Build(local, editorial: false);
        // Keep membership fixed to the report's editorial partition throughout the experiment.
        Topics = WeightedLouvain.Partition(observed);
        urls = Graph.Pages.Select(p => p.Url).ToArray();
        nodes = urls.ToHashSet();
        Sources = Graph.Pages.Where(p => !Directive(p, "nofollow")).Select(p => p.Url).ToHashSet();
        var start = Landing(run.StartUrl);
        Start = nodes.Contains(start) ? start : null;
        pairs = Graph.Links.Select(l => (l.From, l.To)).ToHashSet();
        editorial = TopicGraph.Build(local, editorial: true).Links;
        scale = Math.Max(1, Graph.Links.Select(l => l.Weight).DefaultIfEmpty().Max());
        Before = Evaluate([]);

        static bool Directive(SnapshotPage p, string name) =>
            PageExtractor.HasDirective(p.MetaRobots, name) || PageExtractor.HasDirective(p.XRobotsTag, name);
    }

    internal string? Problem(LinkEdit edit)
    {
        var pair = (edit.From, edit.To);
        if (edit.Action is not ("add" or "remove")) return "unknown action";
        if (!Sources.Contains(edit.From) || !nodes.Contains(edit.To) || edit.From == edit.To)
            return "requires distinct eligible pages and a followable source";
        if (edit.Action == "add" && Existing.Contains(pair)) return "already linked";
        if (edit.Action == "remove" && (!pairs.Contains(pair) || AliasPairs.Contains(pair)))
            return "requires a direct followed pair without redirect aliases";
        return null;
    }

    internal LinkState Evaluate(IEnumerable<LinkEdit> edits)
    {
        var removed = new HashSet<(string, string)>();
        var added = new List<(string From, string To, double Weight)>();
        foreach (var edit in edits)
        {
            if (edit.Action == "remove") removed.Add((edit.From, edit.To));
            else added.Add((edit.From, edit.To, PageExtractor.RegionWeight("main") / scale));
        }
        added.Sort((a, b) => a.From == b.From ? string.CompareOrdinal(a.To, b.To) : string.CompareOrdinal(a.From, b.From));
        var edges = new List<(string From, string To, double Weight)>(Graph.Links.Length + added.Count);
        foreach (var link in Graph.Links)
            if (!removed.Contains((link.From, link.To))) edges.Add((link.From, link.To, link.Weight / scale));
        edges.AddRange(added);
        var rank = PageRankMath.Compute(urls, edges);

        var depth = new Dictionary<string, int>();
        if (Start != null)
        {
            var outgoing = edges.ToLookup(e => e.From, e => e.To);
            var queue = new Queue<string>();
            depth[Start] = 0;
            queue.Enqueue(Start);
            while (queue.TryDequeue(out var from))
                foreach (var to in outgoing[from])
                    if (depth.TryAdd(to, depth[from] + 1)) queue.Enqueue(to);
        }

        double inside = 0, total = 0;
        foreach (var link in editorial)
            if (!removed.Contains((link.From, link.To))) Count(link.From, link.To, link.Weight / scale);
        foreach (var (from, to, weight) in added) Count(from, to, weight);
        return new(rank, depth, total == 0 ? null : inside / total);

        void Count(string from, string to, double weight)
        {
            if (!Topics.TryGetValue(from, out var first) || !Topics.TryGetValue(to, out var second)) return;
            total += weight;
            if (first == second) inside += weight;
        }
    }
}
