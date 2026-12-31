using System.Text;
using System.Text.RegularExpressions;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal static partial class ContentMeasures
{
    // Local tokenizer v1: Unicode letters/digits, invariant lowercase; offsets use UTF-16 in VisibleText.
    [GeneratedRegex(@"[^.!?。！？]+(?:[.!?。！？]+|$)")]
    private static partial Regex SentencePattern();

    internal static void Apply(IReadOnlyList<PageSnapshot> sources, IReadOnlyDictionary<string, SnapshotPage> pages, Func<string, PageSnapshot> resolve)
    {
        var documents = sources.Where(p => resolve(p.Url).Document != null).ToList();
        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var page in documents)
        {
            var words = TextTokens.Tokenize(page.VisibleText);
            foreach (var term in words.Concat(Pairs(words)).Distinct(StringComparer.Ordinal))
                documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
        }
        foreach (var source in documents)
        {
            var destination = pages[source.Url];
            var report = destination.Diagnostics!;
            var text = source.VisibleText;
            var words = TextTokens.Tokenize(text);
            var frequency = words.CountBy(w => w).ToDictionary();
            var pairs = Pairs(words).CountBy(w => w).ToDictionary();
            var title = TextTokens.Tokenize(source.Title);
            var counts = report.Measures;
            counts["bodyTokens"] = words.Count;
            counts["visibleTextUtf16Length"] = text.Length;
            counts["bodyPunctuationRunes"] = text.EnumerateRunes().Count(Rune.IsPunctuation);
            if (resolve(source.Url).Document?.Raw != null) counts["rawTitleTokens"] = TextTokens.Tokenize(source.RawTitle).Count;
            counts["titleTokens"] = title.Count;
            counts["titleTokensExcludingStopWords"] = title.Count(w => !KeywordWords.IsStopWord(w));
            counts["duplicateTitleTokens"] = title.Count - title.Distinct(StringComparer.Ordinal).Count();
            if (title.Count > 0) counts["fractionTitleTokensPresentInBody"] = (double)title.Count(frequency.ContainsKey) / title.Count;
            counts["trigramOccurrences"] = Math.Max(0, words.Count - 2);
            counts["termCorpusPages"] = documents.Count;
            WordRatio(counts, "wholeBodyWordFraction", text);
            WordRatio(counts, "opening512CharsWordFraction", text[..Math.Min(512, text.Length)]);
            report.TextSample = text[..Math.Min(2048, text.Length)];
            counts["shingleTokenWidth"] = 3;
            report.Sentences = SentencePattern().Matches(text).Take(32)
                .Select(m => Span(m, text)).ToList();
            foreach (var term in frequency.Concat(pairs).OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(32))
            {
                var bigram = term.Key.Contains(' ');
                double? npmi = null;
                if (bigram)
                {
                    var parts = term.Key.Split(' ');
                    var joint = (double)term.Value / (words.Count - 1);
                    if (joint is > 0 and < 1)
                    {
                        // Positional marginals use the same N-1 adjacent-pair sample as the joint.
                        var first = frequency[parts[0]] - (words[^1] == parts[0] ? 1 : 0);
                        var second = frequency[parts[1]] - (words[0] == parts[1] ? 1 : 0);
                        npmi = Math.Log(joint / ((double)first * second / Math.Pow(words.Count - 1, 2))) / -Math.Log(joint);
                    }
                }
                var df = documentFrequency[term.Key];
                report.Terms.Add(new(term.Key, bigram, term.Value, df, Math.Log((documents.Count + 1d) / (df + 1d)) + 1, npmi));
            }
        }
    }

    private static TextSpan Span(Match match, string text)
    {
        var end = match.Index + Math.Min(match.Length, 512);
        var contextStart = Math.Max(0, match.Index - 48);
        var contextEnd = Math.Min(text.Length, end + 48);
        return new TextSpan(match.Index, end, text[match.Index..end], contextStart, contextEnd, text[contextStart..contextEnd]);
    }

    private static IEnumerable<string> Pairs(IReadOnlyList<string> words)
    {
        for (var i = 1; i < words.Count; i++) yield return words[i - 1] + " " + words[i];
    }

    private static void WordRatio(Dictionary<string, double> metrics, string name, string text)
    {
        var words = TextTokens.Tokenize(text).Count;
        var punctuation = text.EnumerateRunes().Count(Rune.IsPunctuation);
        if (words + punctuation > 0) metrics[name] = (double)words / (words + punctuation);
    }
}
