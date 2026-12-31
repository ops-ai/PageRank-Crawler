using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal static class SearchCoverage
{
    internal static void Update(RunSnapshot snapshot)
    {
        snapshot.QueryCoverage.Clear();
        snapshot.TitleMatch.Clear();
        var pages = snapshot.Pages.Where(p => !p.GscOnly && p.StatusCode is >= 200 and < 300 && (p.Document != null || p.Diagnostics?.Representation != null || snapshot.EvidenceVersion == null && (p.Title.Length > 0 || p.MetaDescription.Length > 0)))
            .ToDictionary(p => p.Url, StringComparer.Ordinal);
        var components = pages.ToDictionary(e => e.Key, e =>
            (Title:TextTokens.Tokenize(e.Value.Title).ToHashSet(StringComparer.Ordinal),
             Description:TextTokens.Tokenize(e.Value.MetaDescription).ToHashSet(StringComparer.Ordinal),
             Path:TextTokens.Tokenize(Uri.UnescapeDataString(new Uri(e.Key).AbsolutePath)).ToHashSet(StringComparer.Ordinal)));
        foreach (var query in snapshot.Queries)
        {
            if (!pages.TryGetValue(query.Page, out var page)) continue;
            var terms = TextTokens.Tokenize(query.Query).ToHashSet(StringComparer.Ordinal);
            if (terms.Count == 0) continue;
            var (title, description, path) = components[page.Url];
            var matcher = new KeywordMatcher([query.Query]);
            snapshot.QueryCoverage.Add(new QueryCoverage(page.Url, query.Query, terms.Count,
                terms.Count(title.Contains), terms.Count(description.Contains), terms.Count(path.Contains),
                terms.Count(term => title.Contains(term) || description.Contains(term)), query.Impressions)
            {
                KeywordMatcherTitleMatch = matcher.Find(page.Title).Count > 0,
                MatchedTitleTerms = terms.Where(title.Contains).Order(StringComparer.Ordinal).Take(32).ToArray(),
                MatchedDescriptionTerms = terms.Where(description.Contains).Order(StringComparer.Ordinal).Take(32).ToArray(),
                MatchedUrlTerms = terms.Where(path.Contains).Order(StringComparer.Ordinal).Take(32).ToArray()
            });
        }
        Summarize("page", snapshot.QueryCoverage.GroupBy(row => row.Page, StringComparer.Ordinal));
        Summarize("host", snapshot.QueryCoverage.GroupBy(row => new Uri(row.Page).Host, StringComparer.Ordinal));

        void Summarize(string scope, IEnumerable<IGrouping<string, QueryCoverage>> groups)
        {
            foreach (var group in groups)
            {
                var denominator = group.Sum(row => row.Impressions);
                if (denominator <= 0) continue;
                var numerator = group.Sum(row => row.Impressions * row.TitleMatches / row.DistinctQueryTerms);
                snapshot.TitleMatch.Add(new(scope, group.Key, group.Count(), denominator, numerator / denominator));
            }
        }
    }
}
