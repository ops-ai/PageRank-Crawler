using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

/// <summary>Label after clustering. Search metrics and repeated anchor text never seed a topic.</summary>
internal sealed class TopicLabels
{
    internal sealed record Label(string Text, string Basis, Dictionary<string, int> Support, bool Keyword = false)
    {
        public bool Shared => Support.Count >= 2;
        // A keyword mentioned only in body text or secondary headings gets at most one point.
        public bool Targets(string url) => Support.GetValueOrDefault(url) >= (Keyword ? 2 : 1);
        public double Weight(string url) => 1 + Support.GetValueOrDefault(url);
    }

    private readonly record struct Term(string Text, bool Keyword);
    private readonly Dictionary<string, Dictionary<Term, int>> _terms = new(StringComparer.Ordinal);
    private readonly Dictionary<Term, int> _frequency = [];

    public TopicLabels(IEnumerable<SnapshotPage> pages, IEnumerable<KeywordHit> hits)
    {
        foreach (var page in pages)
        {
            var terms = _terms[page.Url] = [];
            foreach (var token in TextTokens.Tokenize(page.Title).Distinct(StringComparer.Ordinal))
                if (Useful(token)) terms[new(token, false)] = 1;
            foreach (var token in TextTokens.Tokenize(page.H1).Distinct(StringComparer.Ordinal))
            {
                var key = new Term(token, false);
                if (Useful(token)) terms[key] = terms.GetValueOrDefault(key) + 2;
            }
        }
        foreach (var hit in hits)
        {
            if (!_terms.TryGetValue(hit.Url, out var terms) || string.IsNullOrWhiteSpace(hit.Keyword)) continue;
            var strength = (hit.TitleHits > 0 ? 2 : 0) + (hit.H1Hits > 0 ? 2 : 0)
                + (hit.UrlHits > 0 ? 2 : 0) + (hit.HeadingHits > 0 || hit.BodyCount > 0 ? 1 : 0);
            var key = new Term(hit.Keyword.Trim().ToLowerInvariant(), true);
            if (strength > 0) terms[key] = Math.Max(strength, terms.GetValueOrDefault(key));
        }
        foreach (var terms in _terms.Values)
            foreach (var term in terms.Keys) _frequency[term] = _frequency.GetValueOrDefault(term) + 1;

        static bool Useful(string token) => token.Length >= 2 && token.Any(char.IsLetter) && !KeywordWords.IsStopWord(token);
    }

    public Label Choose(SnapshotPage[] pages)
    {
        var counts = new Dictionary<Term, int>();
        foreach (var page in pages)
            foreach (var term in _terms[page.Url].Keys) counts[term] = counts.GetValueOrDefault(term) + 1;
        // A site-wide brand or generic phrase cannot distinguish a smaller cluster.
        var candidate = counts.Where(kv => kv.Value >= 2 && (pages.Length == _terms.Count || _frequency[kv.Key] < _terms.Count))
            .OrderByDescending(kv => kv.Key.Keyword)
            .ThenByDescending(kv => kv.Value * Math.Log(1d + (double)_terms.Count / _frequency[kv.Key]))
            .ThenBy(kv => kv.Key.Text, StringComparer.Ordinal).FirstOrDefault();
        if (candidate.Value == 0)
        {
            var title = pages.Select(p => string.IsNullOrWhiteSpace(p.H1) ? p.Title : p.H1)
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            return new(title ?? "Unlabelled", title == null ? "No shared terms" : "Page heading or title only", []);
        }
        var key = candidate.Key;
        var basis = key.Keyword ? "Keyword" : "Title/H1 term";
        var support = pages.Where(p => _terms[p.Url].ContainsKey(key))
            .ToDictionary(p => p.Url, p => _terms[p.Url][key], StringComparer.Ordinal);
        return new(key.Text, $"{basis} on {support.Count}/{pages.Length} pages", support, key.Keyword);
    }
}
