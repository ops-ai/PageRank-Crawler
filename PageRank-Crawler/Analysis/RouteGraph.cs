using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

// Navigation can pass through a noindex page or a noncanonical copy. Canonicals
// themselves are not clicks. TopicGraph retains its own eligibility rules.
internal sealed class RouteGraph
{
    internal sealed record Step(int From, int To, string Href);
    internal sealed record Paths(int[] Distance, Step?[] Previous, List<int> Order);

    public string Name { get; }
    public RunSnapshot Run { get; }
    public SnapshotPage[] Pages { get; }
    public Dictionary<string, int> Destinations { get; }
    public Step[][] Out { get; }
    public int[] In { get; }
    public int Root { get; }
    public Paths Home { get; }
    public int Missing { get; }
    public bool Preview { get; }
    private readonly Dictionary<string, SnapshotPage> _saved;

    public RouteGraph(RunSnapshot run, bool editorial)
    {
        Name = editorial ? "Editorial" : "Structural";
        Run = run;
        var site = Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var start) ? new UrlNormalizer(start) : null;
        bool Internal(string url) => site?.IsInternal(url) == true;
        _saved = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        Pages = run.Pages.Where(p => Internal(p.Url) && Eligible(p)).OrderBy(p => p.Url, StringComparer.Ordinal).ToArray();
        Preview = !Pages.Any(p => p.Indexable) && Pages.Any(p => p.IndexableReason == "noindex");
        Destinations = Pages.Select((p, i) => (p.Url, i)).ToDictionary(t => t.Url, t => t.i, StringComparer.Ordinal);
        foreach (var p in run.Pages)
        {
            if (!IsRedirect(p.StatusCode) || p.GscOnly || !p.RobotsAllowed || p.Error.Length != 0 || !Internal(p.Url)
                || !_saved.TryGetValue(p.FinalUrl, out var final) || final.StatusCode != 200
                || !Destinations.TryGetValue(p.FinalUrl, out var id)) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal) { p.Url };
            var current = p.Url;
            foreach (var hop in p.Redirects)
            {
                if (hop.From != current || !IsRedirect(hop.StatusCode) || !Internal(hop.To) || !seen.Add(hop.To)
                    || current == p.Url && hop.StatusCode != p.StatusCode)
                {
                    current = "";
                    break;
                }
                current = hop.To;
            }
            if (p.Redirects.Count == 0 || current == p.FinalUrl) Destinations.Add(p.Url, id);
        }

        Root = Destinations.GetValueOrDefault(run.StartUrl, -1);
        var follow = Pages.Select(p => !PageExtractor.HasDirective(p.MetaRobots, "nofollow")
            && !PageExtractor.HasDirective(p.XRobotsTag, "nofollow")).ToArray();
        var pairs = new Dictionary<(int, int), Step>();
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in run.Links)
        {
            if (link.External || link.Nofollow || editorial && link.Region != "main"
                || !Destinations.TryGetValue(link.From, out var from) || Pages[from].Url != link.From || !follow[from])
                continue;
            if (!Destinations.TryGetValue(link.To, out var to))
            {
                missing.Add(link.To);
                continue;
            }
            if (from == to) continue;
            // One click per ordered destination pair. Prefer the direct href as evidence.
            if (pairs.TryGetValue((from, to), out var old) &&
                (old.Href == Pages[to].Url || link.To != Pages[to].Url && string.CompareOrdinal(old.Href, link.To) <= 0))
                continue;
            pairs[(from, to)] = new(from, to, link.To);
        }
        Missing = missing.Count;
        var links = pairs.Values.ToLookup(s => s.From);
        Out = Enumerable.Range(0, Pages.Length).Select(i => links[i].OrderBy(s => s.To).ToArray()).ToArray();
        In = new int[Pages.Length];
        foreach (var step in pairs.Values) In[step.To]++;
        Home = Traverse();
    }

    private static bool IsRedirect(int code) => code is 301 or 302 or 303 or 307 or 308;

    private static bool Eligible(SnapshotPage p)
    {
        if (p.StatusCode != 200 || !p.RobotsAllowed || p.GscOnly || p.Error.Length > 0 ||
            p.FinalUrl.Length > 0 && p.FinalUrl != p.Url) return false;
        var type = p.Http?.MediaType?.Split(';', 2)[0].Trim();
        return string.IsNullOrEmpty(type) || type.Equals("text/html", StringComparison.OrdinalIgnoreCase)
            || type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }

    public Paths Traverse(int exclude = -1, Step? cut = null)
    {
        var distance = Enumerable.Repeat(-1, Pages.Length).ToArray();
        var previous = new Step?[Pages.Length];
        var queue = new List<int>();
        if (Root >= 0 && Root != exclude)
        {
            queue.Add(Root);
            distance[Root] = 0;
        }
        for (int j = 0; j < queue.Count; j++)
        {
            var from = queue[j];
            foreach (var step in Out[from])
            {
                if (step.To == exclude || step == cut || distance[step.To] >= 0) continue;
                previous[step.To] = step;
                distance[step.To] = distance[from] + 1;
                queue.Add(step.To);
            }
        }
        return new(distance, previous, queue);
    }

    public string Landing(string url)
    {
        if (!Destinations.TryGetValue(url, out var id)) return "Unknown";
        if (Pages[id].Url == url) return url;
        var p = _saved[url];
        return p.Redirects.Count > 0
            ? url + string.Concat(p.Redirects.Select(h => $" [{h.StatusCode}] → {h.To}"))
            : $"{url} [{p.StatusCode}, final only] → {p.FinalUrl}";
    }

    public string Path(int id, Paths? paths = null)
    {
        paths ??= Home;
        if (Root < 0 || id < 0) return "Unknown";
        if (paths.Distance[id] < 0) return "No observed path";
        var steps = new Stack<string>();
        while (paths.Previous[id] is { } step)
        {
            if (steps.Count == 16)
            {
                steps.Push($"… via {Pages[id].Url} (trace previous URLs in Content Islands or replay)");
                return string.Join(" → ", steps);
            }
            steps.Push(Landing(step.Href));
            id = step.From;
        }
        steps.Push(Landing(Run.StartUrl));
        return string.Join(" → ", steps);
    }
}
