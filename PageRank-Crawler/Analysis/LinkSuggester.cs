using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public static partial class LinkSuggester
{
    public static List<LinkSuggestion> Suggest(RunSnapshot snapshot, int limit = 300)
    {
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var outgoing = snapshot.Links
            .Where(link => !link.External && !link.Nofollow)
            .GroupBy(link => link.From, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(link => link.To).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var suggestions = new List<LinkSuggestion>();
        foreach (var group in snapshot.KeywordHits.GroupBy(hit => hit.Keyword, StringComparer.Ordinal))
        {
            var best = group
                .Where(hit => pages.TryGetValue(hit.Url, out var page) && page.Indexable && (hit.TitleHits > 0 || hit.H1Hits > 0))
                .OrderByDescending(hit => hit.Score)
                .ThenByDescending(hit => pages[hit.Url].IndexablePageRank)
                .FirstOrDefault();
            if (best == null)
                continue;

            var sources = group
                .Where(hit => hit.BodyCount > 0 && !hit.Url.Equals(best.Url, StringComparison.Ordinal))
                .Where(hit => pages.TryGetValue(hit.Url, out var page) && page.Indexable)
                .Where(hit => !outgoing.TryGetValue(hit.Url, out var targets) || !targets.Contains(best.Url))
                .OrderByDescending(hit => hit.BodyCount)
                .ThenByDescending(hit => pages[hit.Url].IndexablePageRank)
                .Take(3);

            foreach (var source in sources)
            {
                suggestions.Add(new LinkSuggestion
                {
                    FromUrl = source.Url,
                    ToUrl = best.Url,
                    Keyword = group.Key,
                    Reason = $"Body mentions \"{group.Key}\" and does not link to the strongest page for it"
                });
                if (suggestions.Count >= limit)
                    return suggestions;
            }
        }

        return suggestions;
    }
}
