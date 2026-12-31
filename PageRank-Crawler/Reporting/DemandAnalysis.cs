using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.DemandImport;

namespace PageRank_Crawler.Reporting;

internal sealed record PageComparison(string ComparedWith, string Url, string Evidence, double? ContentOverlap, double? QueryOverlap,
    string Finding, string Action);

internal sealed record OwnedRanking(Ranking[] Leaders, string[] MappedUrls, string Alignment, string? Review)
{
    internal static OwnedRanking Compare(Ranking[] ranks, DemandScope scope, string owner, DemandCommunities graph)
    {
        var owned = ranks.Where(r => r.Position != null && r.IsOwned(scope)).ToArray();
        if (owned.Length == 0) return new([], [], "Unknown · no current owned rank", null);
        var best = owned.Min(r => r.Position);
        var leaders = owned.Where(r => r.Position == best).ToArray();
        var mapped = leaders.Select(r => new Uri(r.Url))
            .Select(uri => graph.Map(uri.GetLeftPart(UriPartial.Authority) + uri.PathAndQuery)).Distinct().ToArray();
        if (owner == "") return new(leaders, mapped, "Unknown · no preferred URL", "Choose a preferred destination.");
        var origin = new Uri(owner).GetLeftPart(UriPartial.Authority);
        if (mapped.Any(url => new Uri(url).GetLeftPart(UriPartial.Authority) != origin))
            return new(leaders, mapped, "Unknown · incomparable origins", "Verify the baseline and URL mapping.");
        if (!mapped.Contains(owner))
            return new(leaders, mapped, "Unintended owned ranking", "Compare the owned ranking URL with the preferred destination and verify intent.");
        return new(leaders, mapped, leaders.Length == 1 ? "Preferred leads" : "Preferred among tied leaders", null);
    }
}

internal sealed record DemandAssessment(DemandTerm Term, int? CountedVolume, string VolumeEvidence,
    string Preferred, string TestedUrl, GscQueryRow? Property, GscQueryRow[] Pairs, string[] Leaders,
    string Alignment, OwnedRanking Owned, Ranking[] Rankings, string[] Matches, PageComparison[] Comparisons, string PillarAction);

internal sealed class DemandAnalysis
{
    internal DemandSample Sample { get; }
    internal DemandSample? Previous { get; }
    internal SimilarityGroups Queries { get; }
    internal List<DemandAssessment> Terms { get; } = [];
    internal Dictionary<(string, string, string), Ranking> OlderRanks { get; }

    internal DemandAnalysis(DemandSample sample, DemandSample? previous, DemandCommunities graph, SearchInputs plan)
    {
        Sample = sample;
        Previous = previous;
        OlderRanks = (previous?.Rankings ?? []).ToDictionary(r => (r.Query, r.Domain, r.Url));
        var search = sample.Search;
        var pages = (search?.Queries ?? []).Where(q => q.Page != "" && search?.Gsc?.Csv == null).ToArray();
        var properties = (search?.PropertyQueries ?? []).Concat((search?.Queries ?? []).Where(q => q.Page == "")).ToLookup(q => q.Query);
        var pairs = pages.ToLookup(q => q.Query);
        // Keep measured zeroes in the raw table without treating them as landing evidence.
        var impressions = pages.Where(q => q.Impressions > 0);
        Queries = SimilarityGroups.Partition(graph.Pages, impressions.ToLookup(q => graph.Map(q.Page), q => q.Query), "Q", 1);
        var targets = plan.Targets.ToDictionary(t => Key(t.Key), t => t.Value);
        var rankings = sample.Rankings.ToLookup(r => r.Query);
        var byKey = sample.Terms.ToLookup(t => Key(t.Query));
        var originals = sample.Terms.Select(t => t.Query).ToHashSet();
        var variants = rankings.Select(g => g.Key).Concat(properties.Select(g => g.Key)).Concat(pairs.Select(g => g.Key))
            .Distinct().Where(q => !originals.Contains(q)).Order(StringComparer.Ordinal);
        // Include ranking-only and GSC-only evidence. Never sum property or page metrics across spellings.
        var terms = sample.Terms.Concat(variants.Select(query =>
            byKey[Key(query)].FirstOrDefault() is { } matched
                ? matched with { Query = query, Volume = null, Reference = "Variant of " + matched.Reference }
                : new DemandTerm(query, query, null, "", "", "", "", "No keyword row")));
        var lookup = graph.Pages.ToDictionary(p => p.Url);
        foreach (var group in terms.GroupBy(t => Key(t.Canonical)))
        {
            var volumes = group.Select(t => t.Volume).OfType<int>().Distinct().ToArray();
            var counted = group.FirstOrDefault(t => t.Query == t.Canonical && t.Volume != null) ??
                group.FirstOrDefault(t => t.Volume != null) ?? group.First();
            var owners = group.Select(t => targets.GetValueOrDefault(Key(t.Query))).OfType<string>().Distinct().ToArray();
            if (owners.Select(graph.Map).Distinct().Count() > 1)
                throw new InvalidDataException("Conflicting preferred URLs in a demand alias group.");
            foreach (var term in group)
            {
                int? volume = term == counted && volumes.Length == 1 ? volumes[0] : null;
                var evidence = volumes.Length switch
                {
                    0 => "No volume observed",
                    1 => volume == null ? "Counted with " + counted.Query : "Once per alias group",
                    _ => "Conflicting volumes. Check variants before counting."
                };
                var query = term.Query;
                var preferred = targets.GetValueOrDefault(Key(query)) ?? owners.FirstOrDefault() ?? "";
                var owner = graph.Map(preferred);
                var allPairs = pairs[query].OrderByDescending(q => q.Impressions).ThenByDescending(q => q.Clicks)
                    .ThenBy(q => q.Page, StringComparer.Ordinal).ToArray();
                var observed = allPairs.Where(q => q.Impressions > 0).ToArray();
                var leaders = observed.TakeWhile(q => q.Impressions == observed[0].Impressions && q.Clicks == observed[0].Clicks)
                    .Select(q => q.Page).Distinct().ToArray();
                var alignment = allPairs.Length == 0 ? "No paired GSC observation"
                    : leaders.Length == 0 ? "No positive GSC page impressions"
                    : owner == "" ? "No preferred URL"
                    : !leaders.Any(url => graph.Map(url) == owner) ? "Unintended leader. Verify the query and destination."
                    : leaders.Length > 1 ? "Preferred among tied leaders" : "Preferred leads";
                var matches = graph.Matches[Key(query)].Concat(graph.Matches[group.Key]).Distinct().Order(StringComparer.Ordinal).ToArray();
                var observedUrls = observed.Select(q => graph.Map(q.Page)).ToHashSet();
                var matchedUrls = matches.ToHashSet();
                var candidates = observedUrls.Concat(matches).Distinct().ToArray();
                var comparisons = new List<PageComparison>();
                var anchor = owner == "" ? candidates.FirstOrDefault() ?? "" : owner;
                foreach (var url in candidates.Where(u => u != anchor))
                {
                    var reason = matchedUrls.Contains(url)
                        ? observedUrls.Contains(url) ? "GSC and keyword" : "Keyword title/H1/URL"
                        : "Paired GSC";
                    var content = graph.Content.Similarity(anchor, url);
                    var overlap = Queries.Similarity(anchor, url);
                    var (finding, action) = Assess(term, lookup.GetValueOrDefault(anchor), lookup.GetValueOrDefault(url),
                        content, overlap, observedUrls,
                        graph.Content.Features.GetValueOrDefault(anchor)?.Count ?? 0, graph.Evidence);
                    comparisons.Add(new(anchor, url, reason, content, overlap, finding, action));
                }
                if (comparisons.Count == 0)
                    comparisons.Add(new(anchor, "", "No second candidate", null, null, "Insufficient overlap evidence",
                        leaders.Length == 0 ? "Verify the target and obtain paired GSC rows." : "Monitor the observed landing page."));

                var cluster = graph.Editorial.GetValueOrDefault(owner);
                var pillar = owner == "" ? "Choose an owner before proposing a pillar."
                    : cluster == null ? "Check missing or excluded target in Page Stats."
                    : !matches.Contains(owner) ? "Verify title, H1, URL and keyword capture at the preferred page."
                    : cluster.Isolate ? "Review main-content paths to the isolated target."
                    : cluster.Review.Contains("pillar gap", StringComparison.OrdinalIgnoreCase) ? cluster.Review
                    : cluster.Representative != owner ? "Compare the linked representative with the preferred intent."
                    : "Review coverage before expanding this overview.";
                var ranks = rankings[query].OrderBy(r => r.Position ?? int.MaxValue).ThenBy(r => r.Url, StringComparer.Ordinal).ToArray();
                Terms.Add(new(term, volume, evidence, preferred, owner,
                    properties[query].ToArray() is [var one] ? one : null, allPairs, leaders, alignment,
                    OwnedRanking.Compare(ranks, sample.Scope, owner, graph), ranks,
                    matches, comparisons.ToArray(), pillar));
            }
        }
    }

    private static (string Finding, string Action) Assess(DemandTerm term, SnapshotPage? left, SnapshotPage? right,
        double? content, double? queries, HashSet<string> observed, int contentTerms, SnapshotEvidence evidence)
    {
        if (left == null || right == null)
            return ("Incomplete crawl evidence", "Verify both destinations and redirects before comparing intent.");
        var intent = LocalKeywords.Words(term.Cluster + " " + term.Intent);
        var query = LocalKeywords.Words(term.Query);
        if (LocalKeywords.Contains(query, "near me") || LocalKeywords.Contains(query, "nearby") ||
            intent.Split(' ').Any(t => t is "local" or "location" or "locations" or "visit" or "store" or "stores") ||
            evidence.Study(left).Concat(evidence.Study(right)).Any(record => record.Kind == "address"))
            return ("Shared local intent", "Check place, service area and unique local utility. Retain distinct locations.");
        var a = PageRole(left);
        var b = PageRole(right);
        if (a != b)
            return (a == "benchmark" || b == "benchmark" ? "Complementary benchmark" : "Possible complementary tutorial",
                $"Compare {a} and {b} intent. Cross-link useful steps and keep distinct answers.");
        if (content >= .8 && contentTerms >= 3 || queries >= .8 && content >= .5 && contentTerms >= 2)
            return ("Possible duplicate", "Compare full content and unique utility before considering consolidation.");
        if (observed.Contains(left.Url) && observed.Contains(right.Url))
            return ("Potential competing destinations", "Compare answers and clarify the preferred destination where intent overlaps.");
        return ("Shared targeting", "Check intent before changing titles or links. Shared keywords alone are inconclusive.");
    }

    private static string PageRole(SnapshotPage page)
    {
        var path = Uri.TryCreate(page.Url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : "";
        var words = LocalKeywords.Words(path + " " + page.Title + " " + page.H1);
        var tokens = words.Split(' ');
        if (tokens.Any(t => t is "benchmark" or "benchmarks")) return "benchmark";
        if (tokens.Any(t => t is "guide" or "guides" or "tutorial" or "tutorials" or "walkthrough" or "blog" or "docs") ||
            LocalKeywords.Contains(words, "how to")) return "article or tutorial";
        return "landing page";
    }
}
