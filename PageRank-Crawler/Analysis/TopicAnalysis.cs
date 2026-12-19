using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record TopicMember(string Url, bool Indexable, string Reason, string Title, string H1,
    int Inbound, int Outbound, int CrossIn, int CrossOut, string CrossTarget, double Restart, double? Share, bool? Targeted);

internal sealed record TopicCluster(string Id, string Projection, string Label, string Basis, string Representative,
    int Internal, int Inbound, int Outbound, double? Cohesion, string Review, List<TopicMember> Members)
{
    public bool Isolate => Internal + Inbound + Outbound == 0;
}

internal sealed record TopicAnalysis(bool Preview, int Pages, List<TopicCluster> Clusters)
{
    public static TopicAnalysis Build(RunSnapshot snapshot)
    {
        var editorial = TopicGraph.Build(snapshot, editorial: true);
        var labels = new TopicLabels(editorial.Pages, snapshot.KeywordHits);
        var results = new List<TopicCluster>();
        results.AddRange(Analyze(editorial, labels, "Editorial"));
        results.AddRange(Analyze(TopicGraph.Build(snapshot, editorial: false), labels, "Structural"));
        return new(editorial.Preview, editorial.Pages.Length, results);
    }

    private static IEnumerable<TopicCluster> Analyze(TopicGraph graph, TopicLabels labels, string projection)
    {
        var partition = WeightedLouvain.Partition(graph);
        // Scaling all weights together preserves ratios without overflowing sums.
        var scale = graph.Links.Length == 0 ? 1 : graph.Links.Max(link => link.Weight);
        var outbound = graph.Links.ToLookup(l => l.From, StringComparer.Ordinal);
        var inbound = graph.Links.ToLookup(l => l.To, StringComparer.Ordinal);
        foreach (var group in graph.Pages.GroupBy(p => partition[p.Url]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
        {
            var pages = group.ToArray();
            var label = labels.Choose(pages);
            var inside = new List<(string From, string To, double Weight)>();
            var members = new List<TopicMember>();
            double boundary = 0;
            foreach (var page in pages)
            {
                var incoming = 0;
                var outgoing = 0;
                var crossIn = 0;
                var crossOut = 0;
                SnapshotLink? strongest = null;
                foreach (var edge in outbound[page.Url])
                {
                    if (partition[edge.To] == group.Key)
                    {
                        inside.Add((edge.From, edge.To, edge.Weight / scale));
                        outgoing++;
                    }
                    else
                    {
                        crossOut++;
                        boundary += edge.Weight / scale;
                        if (strongest == null || edge.Weight > strongest.Weight) strongest = edge;
                    }
                }
                foreach (var edge in inbound[page.Url])
                {
                    if (partition[edge.From] == group.Key) incoming++;
                    else
                    {
                        crossIn++;
                        boundary += edge.Weight / scale;
                    }
                }
                members.Add(new(page.Url, page.Indexable, page.IndexableReason, page.Title, page.H1,
                    incoming, outgoing, crossIn, crossOut, strongest?.To ?? "", label.Weight(page.Url), null,
                    label.Shared ? label.Targets(page.Url) : null));
            }
            if (inside.Count > 0)
            {
                var prior = members.ToDictionary(m => m.Url, m => m.Restart, StringComparer.Ordinal);
                var authority = PageRankMath.Compute(prior.Keys, inside, 50, .85, prior);
                members = members.Select(m => m with { Share = authority[m.Url] })
                    .OrderByDescending(m => m.Share).ThenBy(m => m.Url, StringComparer.Ordinal).ToList();
            }
            var volume = 2 * inside.Sum(edge => edge.Weight);
            var cohesion = volume + boundary > 0 ? volume / (volume + boundary) : (double?)null;
            var review = Review(projection, members, cohesion, label);
            yield return new($"{projection[0]}{group.Key + 1:D4}", projection, label.Text, label.Basis, members[0].Url,
                inside.Count, members.Sum(m => m.CrossIn), members.Sum(m => m.CrossOut), cohesion, review, members);
        }
    }

    private static string Review(string projection, List<TopicMember> members, double? cohesion, TopicLabels.Label label)
    {
        if (cohesion == null)
            return projection == "Editorial" ? "Isolate. Check main-content links and region capture."
                : "Isolate. Verify crawl coverage and followed links.";
        var mismatch = members[0].Targeted == false;
        var gap = projection == "Editorial" && members.Count >= 3 && label.Shared
            && !members.Any(m => m.Targeted == true && m.Inbound * 2 >= members.Count - 1);
        if (mismatch)
        {
            var fields = label.Keyword ? "title/H1/URL" : "title/H1";
            var action = gap ? "Possible pillar gap." : "Review the pillar.";
            return $"Topic mismatch. Representative lacks a {fields} match. {action}";
        }
        if (gap) return "Possible pillar gap. Check whether related pages should link to a common overview.";
        if (projection == "Structural") return "Compare membership with Editorial to check menu effects.";
        if (members.Count < 3 || !label.Shared) return "Limited evidence. Verify shared intent before choosing a pillar.";
        return "Check that the linked topic page answers the shared intent.";
    }
}
