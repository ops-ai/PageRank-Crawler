using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public sealed class KeywordMatcher
{
    private readonly AhoCorasick.Trie<string, string> _trie = new();
    private readonly bool _ready;

    public KeywordMatcher(IEnumerable<string> keywords)
    {
        foreach (var keyword in keywords.Select(keyword => keyword.Trim().ToLowerInvariant()).Where(keyword => keyword.Length > 0).Distinct())
        {
            var tokens = TextTokens.Tokenize(keyword);
            if (tokens.Count > 0)
                _trie.Add(tokens, keyword);
        }

        _trie.Build();
        _ready = true;
    }

    public IReadOnlyDictionary<string, int> Count(string? text)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!_ready || string.IsNullOrWhiteSpace(text))
            return counts;

        foreach (var keyword in _trie.Find(TextTokens.Tokenize(text)))
            counts[keyword] = counts.GetValueOrDefault(keyword) + 1;

        return counts;
    }
}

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

            Apply(page.Url, matcher.Count(page.Title), (hit, _) => hit.TitleHits = 1, Touch);
            Apply(page.Url, matcher.Count(page.H1), (hit, _) => hit.H1Hits = 1, Touch);
            Apply(page.Url, matcher.Count(string.Join('\n', page.Headings)), (hit, _) => hit.HeadingHits = 1, Touch);
            Apply(page.Url, matcher.Count(page.MetaDescription), (hit, _) => hit.MetaHits = 1, Touch);
            Apply(page.Url, matcher.Count(string.Join('\n', page.ImgAlts)), (hit, _) => hit.ImgAltHits = 1, Touch);
            Apply(page.Url, matcher.Count(PathOf(page.Url)), (hit, _) => hit.UrlHits = 1, Touch);
            Apply(page.Url, matcher.Count(page.VisibleText), (hit, count) => hit.BodyCount += count, Touch);
        }

        foreach (var link in links.Where(link => !link.External && link.AnchorText.Length > 0))
        {
            foreach (var keyword in matcher.Count(link.AnchorText).Keys)
                Touch(link.To, keyword, hit => hit.AnchorHits++);
        }

        foreach (var hit in hits.Values)
            hit.RecalculateScore();

        return hits.Values.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Keyword, StringComparer.Ordinal).ToList();
    }

    private static void Apply(
        string url,
        IReadOnlyDictionary<string, int> counts,
        Action<KeywordHit, int> update,
        Action<string, string, Action<KeywordHit>> touch)
    {
        foreach (var (keyword, count) in counts)
            touch(url, keyword, hit => update(hit, count));
    }

    private static string PathOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
}
