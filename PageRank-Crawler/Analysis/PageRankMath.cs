namespace PageRank_Crawler.Analysis;

public static class PageRankMath
{
    public static Dictionary<string, double> Compute(
        IReadOnlyCollection<string> nodes,
        IReadOnlyCollection<(string From, string To, double Weight)> edges,
        int iterations = 20,
        double damping = 0.85) => Compute(nodes, edges, iterations, damping, null);

    // Personalization applies to restarts and dangling mass alike. The public
    // site-wide calculation keeps its uniform distribution.
    internal static Dictionary<string, double> Compute(
        IReadOnlyCollection<string> nodes,
        IReadOnlyCollection<(string From, string To, double Weight)> edges,
        int iterations,
        double damping,
        IReadOnlyDictionary<string, double>? personalization)
    {
        var unique = nodes.Distinct(StringComparer.Ordinal).ToList();
        var index = new Dictionary<string, int>(unique.Count, StringComparer.Ordinal);
        for (var i = 0; i < unique.Count; i++)
            index[unique[i]] = i;

        var count = unique.Count;
        var scores = new Dictionary<string, double>(count, StringComparer.Ordinal);
        if (count == 0)
            return scores;

        var incoming = new List<(int From, double Weight)>[count];
        var outWeight = new double[count];
        for (var i = 0; i < count; i++)
            incoming[i] = [];

        foreach (var (from, to, weight) in edges)
        {
            if (weight <= 0 || !index.TryGetValue(from, out var source) || !index.TryGetValue(to, out var target) || source == target)
                continue;

            incoming[target].Add((source, weight));
            outWeight[source] += weight;
        }

        var total = personalization?.Values.Sum() ?? count;
        var restart = personalization == null ? null : unique.Select(url => personalization[url] / total).ToArray();
        var rank = restart?.ToArray() ?? new double[count];
        var next = new double[count];
        if (restart == null) Array.Fill(rank, 1d / count);
        var baseRank = (1d - damping) / count;

        for (var iteration = 0; iteration < iterations; iteration++)
        {
            double dangling = 0;
            for (var i = 0; i < count; i++)
            {
                if (outWeight[i] == 0)
                    dangling += rank[i];
            }

            var danglingShare = damping * dangling / count;
            var restartMass = 1d - damping + damping * dangling;
            for (var i = 0; i < count; i++)
            {
                double incomingRank = 0;
                foreach (var (from, weight) in incoming[i])
                    incomingRank += rank[from] * (weight / outWeight[from]);

                var reset = restart == null ? baseRank + danglingShare : restartMass * restart[i];
                next[i] = reset + damping * incomingRank;
            }

            (rank, next) = (next, rank);
        }

        for (var i = 0; i < count; i++)
            scores[unique[i]] = rank[i];

        return scores;
    }
}

public static class RankGraph
{
    public static List<(string From, string To, double Weight)> IndexableEdges(Models.RunSnapshot snapshot)
    {
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var folded = new Dictionary<(string From, string To), double>();
        foreach (var link in snapshot.Links)
        {
            if (link.External || link.Nofollow || !pages.TryGetValue(link.From, out var source) || !source.Indexable)
                continue;

            var targetUrl = link.To;
            if (pages.TryGetValue(link.To, out var target) && target.IndexableTarget.Length > 0)
                targetUrl = target.IndexableTarget;

            if (!pages.TryGetValue(targetUrl, out var resolved) || !resolved.Indexable || source.Url == resolved.Url)
                continue;

            var key = (source.Url, resolved.Url);
            folded[key] = folded.GetValueOrDefault(key) + (link.Weight <= 0 ? 1 : link.Weight);
        }

        return folded.Select(pair => (pair.Key.From, pair.Key.To, pair.Value)).ToList();
    }
}
