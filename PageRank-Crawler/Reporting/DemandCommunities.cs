using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

// Build the three similarity graphs independently. A shared editorial link is never a feature.
internal sealed record SimilarityGroups(Dictionary<string, HashSet<string>> Features,
    Dictionary<string, string> Membership, int SkippedFeatures)
{
    internal static SimilarityGroups Partition(SnapshotPage[] pages, ILookup<string, string> features, string prefix, int minimum)
    {
        var sets = pages.ToDictionary(p => p.Url, p => features[p.Url].ToHashSet(StringComparer.Ordinal));
        var postings = sets.SelectMany(p => p.Value.Select(f => (Feature: f, Url: p.Key))).ToLookup(p => p.Feature, p => p.Url);
        var common = new Dictionary<(string From, string To), int>();
        var skipped = 0;
        foreach (var group in postings.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var urls = group.Order(StringComparer.Ordinal).ToArray();
            if (urls.Length > 64 || common.Count + urls.Length * (urls.Length - 1) / 2 > 250_000)
            {
                skipped++;
                continue;
            }
            for (var i = 0; i < urls.Length; i++)
                for (var j = i + 1; j < urls.Length; j++)
                {
                    var pair = (urls[i], urls[j]);
                    common[pair] = common.GetValueOrDefault(pair) + 1;
                }
        }

        var edges = common.Where(pair => pair.Value >= minimum)
            .OrderBy(pair => pair.Key.From, StringComparer.Ordinal).ThenBy(pair => pair.Key.To, StringComparer.Ordinal)
            .Select(pair => new SnapshotLink
            {
                From = pair.Key.From, To = pair.Key.To,
                Weight = (double)pair.Value / (sets[pair.Key.From].Count + sets[pair.Key.To].Count - pair.Value)
            }).Where(e => e.Weight >= .25).ToArray();
        var nodes = edges.SelectMany(e => new[] { e.From, e.To }).ToHashSet();
        var groups = WeightedLouvain.Partition(new(pages.Where(p => nodes.Contains(p.Url)).ToArray(), edges, false));
        return new(sets, groups.ToDictionary(g => g.Key, g => $"{prefix}{g.Value + 1:D4}"), skipped);
    }

    internal double? Similarity(string left, string right)
    {
        if (!Features.TryGetValue(left, out var a) || !Features.TryGetValue(right, out var b) ||
            a.Count == 0 || b.Count == 0) return null;
        var matches = a.Count(b.Contains);
        return (double)matches / (a.Count + b.Count - matches);
    }
}

internal sealed class DemandCommunities
{
    internal SnapshotPage[] Pages { get; }
    internal SnapshotEvidence Evidence { get; }
    internal bool Preview { get; }
    internal Dictionary<string, TopicCluster> Editorial { get; }
    internal Dictionary<string, TopicCluster> Structural { get; }
    internal SimilarityGroups Keywords { get; }
    internal SimilarityGroups Content { get; }
    internal ILookup<string, string> Matches { get; }
    private readonly string origin;
    private readonly string? baseline;
    private readonly SearchInputs inputs;

    internal DemandCommunities(RunSnapshot run, SearchInputs plan)
    {
        inputs = plan;
        Evidence = SnapshotEvidence.For(run);
        origin = new Uri(run.StartUrl).GetLeftPart(UriPartial.Authority);
        baseline = plan.Baseline == null ? null : new Uri(plan.Baseline.StartUrl).GetLeftPart(UriPartial.Authority);
        var topics = TopicAnalysis.Build(run);
        Preview = topics.Preview;
        Dictionary<string, TopicCluster> Index(string projection) => topics.Clusters.Where(c => c.Projection == projection)
            .SelectMany(c => c.Members.Select(p => (p.Url, Cluster: c))).ToDictionary(p => p.Url, p => p.Cluster);
        Editorial = Index("Editorial");
        Structural = Index("Structural");
        Pages = run.Pages.Where(p => Editorial.ContainsKey(p.Url)).OrderBy(p => p.Url, StringComparer.Ordinal).ToArray();
        var hits = run.KeywordHits.Where(h => (h.TitleHits > 0 || h.H1Hits > 0 || h.UrlHits > 0) && Editorial.ContainsKey(h.Url))
            .Select(h => (h.Url, Term: DemandImport.Key(h.Keyword))).Distinct().ToArray();
        Matches = hits.ToLookup(h => h.Term, h => h.Url);
        var brands = plan.Brands.Select(LocalKeywords.Words).ToHashSet();
        var brandTokens = plan.Brands.SelectMany(TextTokens.Tokenize).ToHashSet();
        var topical = hits.Where(h => !brands.Contains(LocalKeywords.Words(h.Term)));
        Keywords = SimilarityGroups.Partition(Pages, topical.ToLookup(h => h.Url, h => h.Term), "K", 1);
        var words = Pages.SelectMany(p => TextTokens.Tokenize(p.Title + " " + p.H1)
            .Where(t => !KeywordWords.IsStopWord(t) && !brandTokens.Contains(t)).Select(t => (p.Url, Token: t)));
        Content = SimilarityGroups.Partition(Pages, words.ToLookup(t => t.Url, t => t.Token), "C", 2);
    }

    internal string Map(string url)
    {
        if (inputs.Redirects.TryGetValue(url, out var mapped)) url = mapped;
        if (baseline != null && baseline != origin && url.StartsWith(baseline + "/", StringComparison.Ordinal))
            return origin + url[baseline.Length..];
        return url;
    }
}
