using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public static class KeywordAnalyzer
{
    public static List<KeywordHit> Analyze(IReadOnlyList<PageSnapshot> pages, IReadOnlyList<SnapshotLink> links, IEnumerable<string> keywords)
    {
        var matcher = new KeywordMatcher(keywords);
        var hits = new Dictionary<(string Url, string Keyword), KeywordHit>();

        void Touch(string url, string keyword, Action<KeywordHit> update)
        {
            if (!hits.TryGetValue((url, keyword), out var hit))
            {
                hit = new KeywordHit { Url = url, Keyword = keyword };
                hits[(url, keyword)] = hit;
            }

            update(hit);
        }

        foreach (var page in pages)
        {
            if (page.StatusCode != 200)
                continue;

            void Mark(IEnumerable<string> found, Action<KeywordHit> update)
            {
                foreach (var keyword in found)
                    Touch(page.Url, keyword, update);
            }

            Mark(matcher.Find(page.Title), hit => hit.TitleHits = 1);
            Mark(matcher.Find(page.H1), hit => hit.H1Hits = 1);
            // Each heading and each image stands alone: words from two of them do not make one keyword.
            foreach (var heading in page.Headings)
                Mark(matcher.Find(heading), hit => hit.HeadingHits = 1);
            Mark(matcher.Find(page.MetaDescription), hit => hit.MetaHits = 1);
            foreach (var alt in page.ImgAlts)
                Mark(matcher.Find(alt), hit => hit.ImgAltHits = 1);
            Mark(matcher.Find(PathOf(page.Url)), hit => hit.UrlHits = 1);
            foreach (var (keyword, count) in matcher.Count(page.VisibleText))
                Touch(page.Url, keyword, hit => hit.BodyCount += count);
        }

        // The same anchor text repeats on every page that shares a menu, so match each text once.
        var byAnchor = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var link in links.Where(link => !link.External && link.AnchorText.Length > 0))
        {
            if (!byAnchor.TryGetValue(link.AnchorText, out var found))
                byAnchor[link.AnchorText] = found = matcher.Find(link.AnchorText);
            foreach (var keyword in found)
                Touch(link.To, keyword, hit => hit.AnchorHits++);
        }

        foreach (var hit in hits.Values)
            hit.RecalculateScore();

        return hits.Values.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Keyword, StringComparer.Ordinal).ToList();
    }

    private static string PathOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
}
