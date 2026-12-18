namespace PageRank_Crawler.Analysis;

/// <summary>
/// Decides whether a text is about a keyword the way a search engine would, not by exact phrase.
/// Case and punctuation are ignored. Small words (in, of, the) are ignored. Word order is ignored.
/// Singular and plural are one word, a state name and its code are one word, and a keyword written
/// as one word matches the two words on the page (bookshop, book shop).
/// </summary>
public sealed class KeywordMatcher
{
    /// <summary>In body text the words of a keyword may have this many other words among them.</summary>
    private const int BodySlack = 3;

    private readonly Dictionary<string, List<Entry>> _byRarestWord = new(StringComparer.Ordinal);

    public KeywordMatcher(IEnumerable<string> keywords)
    {
        var entries = keywords
            .Select(keyword => keyword.Trim().ToLowerInvariant())
            .Where(keyword => keyword.Length > 0)
            .Distinct()
            .Select(keyword => new Entry(keyword, KeywordWords.OfKeyword(keyword)))
            .Where(entry => entry.Length > 0)
            .ToList();

        var frequency = entries.SelectMany(entry => entry.Needed.Keys).GroupBy(word => word, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        // A text can only match a keyword if it holds the keyword's rarest word, so file each keyword under that word.
        foreach (var entry in entries)
        {
            var rarest = entry.Needed.Keys.OrderBy(word => frequency[word]).ThenBy(word => word, StringComparer.Ordinal).First();
            if (!_byRarestWord.TryGetValue(rarest, out var list))
                _byRarestWord[rarest] = list = [];
            list.Add(entry);
        }
    }

    /// <summary>Keywords whose words are all in the text, wherever they stand. For a title, a heading, a link.</summary>
    public IReadOnlyCollection<string> Find(string? text)
        => Match(text, _ => int.MaxValue).Keys;

    /// <summary>How many times each keyword's words stand close together in the text. For body text.</summary>
    public IReadOnlyDictionary<string, int> Count(string? text)
        => Match(text, entry => entry.Length + BodySlack);

    private Dictionary<string, int> Match(string? text, Func<Entry, int> window)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (_byRarestWord.Count == 0 || string.IsNullOrWhiteSpace(text))
            return counts;

        var positions = KeywordWords.PositionsIn(text);
        foreach (var word in positions.Keys)
        {
            if (!_byRarestWord.TryGetValue(word, out var entries))
                continue;

            foreach (var entry in entries)
            {
                var count = Occurrences(entry, positions, window(entry));
                if (count > 0)
                    counts[entry.Keyword] = count;
            }
        }

        return counts;
    }

    /// <summary>Counts stretches of the text, none overlapping, that hold every word of the keyword within the window.</summary>
    private static int Occurrences(Entry entry, Dictionary<string, List<int>> positions, int window)
    {
        var found = new List<(int Position, string Word)>();
        foreach (var (word, needed) in entry.Needed)
        {
            if (!positions.TryGetValue(word, out var at) || at.Count < needed)
                return 0;
            found.AddRange(at.Select(position => (position, word)));
        }

        found.Sort((left, right) => left.Position.CompareTo(right.Position));

        var have = new Dictionary<string, int>(StringComparer.Ordinal);
        var complete = 0;
        var count = 0;
        var start = 0;
        for (var end = 0; end < found.Count; end++)
        {
            var word = found[end].Word;
            have[word] = have.GetValueOrDefault(word) + 1;
            if (have[word] == entry.Needed[word])
                complete++;

            while (complete == entry.Needed.Count)
            {
                if (found[end].Position - found[start].Position < window)
                {
                    count++;
                    have.Clear();
                    complete = 0;
                    start = end + 1;
                    break;
                }

                var first = found[start].Word;
                if (have[first] == entry.Needed[first])
                    complete--;
                have[first]--;
                start++;
            }
        }

        return count;
    }

    private sealed class Entry
    {
        public Entry(string keyword, IReadOnlyList<string> words)
        {
            Keyword = keyword;
            Length = words.Count;
            Needed = words.GroupBy(word => word, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        }

        public string Keyword { get; }
        public int Length { get; }
        public Dictionary<string, int> Needed { get; }
    }
}

/// <summary>Turns text into the words that keyword matching compares.</summary>
public static class KeywordWords
{
    private static readonly HashSet<string> Small = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "at", "by", "for", "in", "of", "on", "or", "the", "to", "with"
    };

    internal static bool IsStopWord(string word) => Small.Contains(word);

    // Maine is left out: its code is "me", and "near me" would then match pages about Maine.
    private static readonly Dictionary<string, string> States = new(StringComparer.Ordinal)
    {
        ["alabama"] = "al", ["alaska"] = "ak", ["arizona"] = "az", ["arkansas"] = "ar", ["california"] = "ca",
        ["colorado"] = "co", ["connecticut"] = "ct", ["delaware"] = "de", ["florida"] = "fl", ["georgia"] = "ga",
        ["hawaii"] = "hi", ["idaho"] = "id", ["illinois"] = "il", ["indiana"] = "in", ["iowa"] = "ia",
        ["kansas"] = "ks", ["kentucky"] = "ky", ["louisiana"] = "la", ["maryland"] = "md", ["massachusetts"] = "ma",
        ["michigan"] = "mi", ["minnesota"] = "mn", ["mississippi"] = "ms", ["missouri"] = "mo", ["montana"] = "mt",
        ["nebraska"] = "ne", ["nevada"] = "nv", ["new hampshire"] = "nh", ["new jersey"] = "nj", ["new mexico"] = "nm",
        ["new york"] = "ny", ["north carolina"] = "nc", ["north dakota"] = "nd", ["ohio"] = "oh", ["oklahoma"] = "ok",
        ["oregon"] = "or", ["pennsylvania"] = "pa", ["rhode island"] = "ri", ["south carolina"] = "sc",
        ["south dakota"] = "sd", ["tennessee"] = "tn", ["texas"] = "tx", ["utah"] = "ut", ["vermont"] = "vt",
        ["virginia"] = "va", ["washington"] = "wa", ["west virginia"] = "wv", ["wisconsin"] = "wi", ["wyoming"] = "wy"
    };

    // Explicit geographic qualifiers can safely recognize Maine, unlike general keyword matching.
    internal static string? UsStateCode(string region) => region switch
    {
        "maine" or "me" => "me",
        "district of columbia" or "dc" => "dc",
        _ => States.TryGetValue(region, out var code) ? code :
            region.Length == 2 && States.ContainsValue(region) ? region : null
    };

    /// <summary>
    /// The words a page must hold for the keyword. Small words are dropped, except the last word:
    /// there a small word is usually a state (book shop richmond in).
    /// </summary>
    public static IReadOnlyList<string> OfKeyword(string keyword)
    {
        var words = Normalize(keyword);
        var kept = words.Where((word, index) => !Small.Contains(word) || index == words.Count - 1).ToList();
        return kept.Count > 0 ? kept : words;
    }

    /// <summary>
    /// Where each word stands in the text. Small words do not move the position on, so they add no distance.
    /// Two neighbouring words are also listed joined, so "book shop" holds "bookshop".
    /// </summary>
    public static Dictionary<string, List<int>> PositionsIn(string text)
    {
        var positions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var words = Normalize(text);
        var position = 0;
        for (var index = 0; index < words.Count; index++)
        {
            Add(words[index]);
            if (index + 1 < words.Count)
                Add(words[index] + words[index + 1]);
            if (!Small.Contains(words[index]))
                position++;
        }

        return positions;

        void Add(string word)
        {
            if (!positions.TryGetValue(word, out var at))
                positions[word] = at = [];
            at.Add(position);
        }
    }

    private static List<string> Normalize(string text)
    {
        var tokens = TextTokens.Tokenize(text);
        var words = new List<string>(tokens.Count);
        for (var index = 0; index < tokens.Count; index++)
        {
            if (index + 1 < tokens.Count && States.TryGetValue(tokens[index] + " " + tokens[index + 1], out var twoWordState))
            {
                words.Add(twoWordState);
                index++;
            }
            else if (States.TryGetValue(tokens[index], out var state))
            {
                words.Add(state);
            }
            else
            {
                words.Add(Singular(tokens[index]));
            }
        }

        return words;
    }

    private static string Singular(string word)
    {
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
            return word[..^3] + "y";
        if (word.Length > 4 && (word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal)
            || word.EndsWith("sses", StringComparison.Ordinal) || word.EndsWith("xes", StringComparison.Ordinal) || word.EndsWith("zes", StringComparison.Ordinal)))
            return word[..^2];
        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)
            && !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal))
            return word[..^1];
        return word;
    }
}
