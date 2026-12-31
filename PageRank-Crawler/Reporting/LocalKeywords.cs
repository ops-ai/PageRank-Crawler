using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record LocalIntentEvidence(string Opportunity = "Low", string[]? Targets = null,
    string[]? Suggestions = null, string SuggestedUrl = "", GscQueryRow[]? Queries = null);

// Resolve the place before comparing topics. KeywordMatcher deliberately ignores order,
// which is helpful for topics but would conflate places such as York and New York.
internal sealed class LocalKeywords
{
    private sealed record Place(CityMarket Market, string Area);
    private sealed class Topics
    {
        public List<string> Targets { get; } = [];
        public Subjects Subjects { get; } = new();
        public Dictionary<string, string> Templates { get; } = [];
        public List<GscQueryRow> Queries { get; } = [];
    }

    private readonly Dictionary<Place, Topics> places = [];
    private readonly Subjects generic = new();
    private readonly Dictionary<string, string> nearby = [];
    private readonly HashSet<string> brandPrefixes;
    private readonly ILookup<string, CityMarket> markets;
    private readonly Names cities;
    private readonly Names neighborhoods;
    private readonly ILookup<string, CityMarket> areaMarkets;

    private sealed class Names(IEnumerable<string> names)
    {
        private readonly ILookup<string, string> byFirstWord = names.Where(n => n.Length > 0)
            .Distinct().ToLookup(n => n.Split(' ')[0]);

        public string[] Find(string words)
        {
            var matches = words.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(word => byFirstWord[word]).Distinct().Where(n => Contains(words, n)).ToArray();
            if (matches.Length < 2) return matches;
            // A longer name can contain a different place. Two independent names stay ambiguous.
            var longest = matches.MaxBy(n => n.Length)!;
            var rest = Remove(words, longest);
            return matches.All(n => Contains(longest, n) && !Contains(rest, n)) ? [longest] : matches;
        }
    }

    internal static string Words(string text) => string.Join(' ', TextTokens.Tokenize(text.Normalize()));
    internal static bool Contains(string text, string name) => name.Length > 0 &&
        (" " + text + " ").Contains(" " + name + " ", StringComparison.Ordinal);

    private static string Remove(string text, string name) => name.Length == 0 ? text :
        (" " + text + " ").Replace(" " + name + " ", " ", StringComparison.Ordinal).Trim();

    internal static CityMarket Market(NeighborhoodArea a) => new(a.City, a.Region, a.Country);
    internal static CityMarket Key(CityMarket m)
    {
        var country = Words(m.Country);
        var region = Words(m.Region);
        if (country == "us") region = KeywordWords.UsStateCode(region) ?? region;
        return new(Words(m.City), region, country);
    }

    public LocalKeywords(RunSnapshot run, IEnumerable<CityMarket> inventory, IReadOnlyList<StoreSite> stores,
        IReadOnlyList<NeighborhoodArea>? areas = null)
    {
        // A city can occur in the address inventory even when it has no mapped
        // neighborhoods. Reserve the whole city name before matching any area.
        var evidence = SnapshotEvidence.For(run);
        var addresses = run.Pages.SelectMany(p => evidence.Study(p)).Where(r => r.Kind == "address")
            .Select(r => new CityMarket(r.Values.GetValueOrDefault("locality", ""),
                r.Values.GetValueOrDefault("region", ""), r.Values.GetValueOrDefault("countryCode", "")))
            .Where(m => m.City.Length > 0 && m.Region.Length > 0 && m.Country.Length > 0);
        markets = inventory.Concat(addresses).Select(Key).Distinct().ToLookup(m => m.City);
        brandPrefixes = stores.Select(s => BrandPrefix(s.Brand)).Where(b => b.Length > 0).ToHashSet();
        cities = new Names(markets.Select(g => g.Key));
        areaMarkets = (areas ?? []).ToLookup(a => Words(a.Name), a => Key(Market(a)));
        neighborhoods = new Names(areaMarkets.Select(g => g.Key));
        var fallback = new Dictionary<string, string>();
        var keywords = run.Keywords.Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(k => (Keyword: k, Words: Words(k)))
            .Select(k => (k.Keyword, k.Words, Parsed: Parse(k.Words)))
            .Where(k => k.Parsed.Subject.Length > 0)
            .OrderBy(k => k.Parsed.Place?.Area.Length > 0); // Process area targets after site and city topics.
        foreach (var (keyword, words, parsed) in keywords)
        {
            var (place, subject) = parsed;
            var signature = Signature(subject);
            if (place == null)
            {
                // An unknown city followed by a state is not a reusable topic.
                var topic = Remove(words, "near me");
                if (Suffixes(topic).Any(s => KeywordWords.UsStateCode(s) != null)) continue;
                generic.Add(subject);
                if (Contains(words, "near me")) nearby.TryAdd(signature, words);
                else fallback.TryAdd(signature, $"{words} near me");
            }
            else
            {
                // An unqualified area could be a substring of an unknown city.
                // Require independent support for the remaining topic.
                if (place.Area.Length > 0 && !Contains(words, place.Market.City) &&
                    !Relevant(place with { Area = "" }, subject)) continue;
                var topics = Get(place);
                topics.Targets.Add(keyword);
                topics.Subjects.Add(subject);
                topics.Templates.TryAdd(signature, keyword);
            }
        }
        if (nearby.Count == 0) nearby = fallback;

        if (!run.GscImported || run.Keywords.Count == 0) return;
        foreach (var query in run.Queries)
        {
            var (place, subject) = Parse(Words(query.Query), query: true);
            if (place == null || subject.Length == 0) continue;
            if (!Relevant(place, subject)) continue;
            if (query.Page == "" || NeighborhoodInputs.Internal(run, query.Page))
                Get(place).Queries.Add(query);
        }
    }

    private bool Relevant(Place place, string subject) => generic.Contains(subject)
        || Get(place).Subjects.Contains(subject) || (place.Area != "" && Get(place with { Area = "" }).Subjects.Contains(subject));

    private Topics Get(Place place)
    {
        if (!places.TryGetValue(place, out var topics)) places.Add(place, topics = new());
        return topics;
    }

    // All meaningful words must be accounted for. A partial match could silently
    // credit another market, an unrelated topic or a recruitment search.
    private static string Signature(string subject) =>
        string.Join(' ', KeywordWords.OfKeyword(subject).Order(StringComparer.Ordinal));

    // As in KeywordMatcher, allow one compound word to stand for two adjacent
    // words. Compare the entire remaining topic so extra query words cannot pass.
    private sealed class Subjects
    {
        private readonly HashSet<string> exact = [], compounds = [], headings = [];
        private KeywordMatcher? matcher;

        private static IEnumerable<string> Joined(string subject)
        {
            var words = KeywordWords.OfKeyword(subject).ToArray();
            for (int i = 1; i < words.Length; i++)
            {
                var joined = words.Take(i - 1).Append(words[i - 1] + words[i]).Concat(words.Skip(i + 1));
                yield return string.Join(' ', joined.Order(StringComparer.Ordinal));
            }
        }

        public void Add(string subject)
        {
            exact.Add(Signature(subject));
            headings.Add(subject);
            foreach (var joined in Joined(subject))
            {
                compounds.Add(joined);
                headings.Add(joined);
            }
        }

        public bool Contains(string subject)
        {
            var signature = Signature(subject);
            return exact.Contains(signature) || compounds.Contains(signature) || Joined(subject).Any(exact.Contains);
        }

        public bool InHeading(string text) => (matcher ??= new KeywordMatcher(headings)).Find(text).Count > 0;
    }

    private (Place? Place, string Subject) Parse(string words, bool query = false)
    {
        var cityNames = cities.Find(words);
        if (cityNames.Length > 1 || (query && cityNames.Length == 0)) return (null, "");
        var rest = cityNames.Length == 0 ? words : Remove(words, cityNames[0]);
        var names = neighborhoods.Find(rest);
        if (names.Length > 1) return (null, "");
        var area = names.FirstOrDefault() ?? "";
        var market = cityNames.Length == 0 ? (areaMarkets[area].Distinct().ToArray() is [var one] ? one : null)
            : Resolve(cityNames[0], words);
        if (market == null && (cityNames.Length > 0 || area.Length > 0)) return (null, "");
        if (area.Length > 0 && areaMarkets[area].Count(m => m == market) != 1) return (null, "");

        rest = Remove(rest, area);
        if (market != null)
        {
            if (cityNames.Length > 0) rest = Remove(rest, RegionAfter(market.City, words));
            rest = Remove(rest, market.Country);
            rest = Remove(rest, market.Region);
            if (market.Country == "us")
            {
                var region = Signature(market.Region);
                rest = Remove(rest, region);
                // The inventory may have a code while the keyword spells out the state.
                foreach (var suffix in Suffixes(rest))
                    if (KeywordWords.UsStateCode(suffix) == region) { rest = Remove(rest, suffix); break; }
            }
        }
        rest = Remove(Remove(rest, "near me"), "near");
        rest = string.Join(' ', rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !KeywordWords.IsStopWord(w)));
        return (market == null ? null : new Place(market, area), rest);
    }

    private static IEnumerable<string> Suffixes(string words)
    {
        var parts = words.Split(' ');
        yield return parts[^1];
        if (parts.Length > 1) yield return $"{parts[^2]} {parts[^1]}";
    }

    // Read the qualifier following the city. A conflicting region is still a
    // conflict when the inventory happens to include only one of the two cities.
    private static string RegionAfter(string city, string words)
    {
        var padded = " " + words + " ";
        var index = padded.IndexOf(" " + city + " ", StringComparison.Ordinal);
        var after = padded[(index + city.Length + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (after.Length == 0) return "";
        if (after.Length > 1 && !KeywordWords.IsStopWord(after[0]) &&
            KeywordWords.OfKeyword($"{after[0]} {after[1]}") is [{ Length: 2 }])
            return $"{after[0]} {after[1]}";
        var first = after[0];
        if (KeywordWords.IsStopWord(first) && after.Length > 1) return "";
        return Signature(first).Length == 2 || KeywordWords.UsStateCode(first) != null ? first : "";
    }

    private CityMarket? Resolve(string city, string words)
    {
        var region = RegionAfter(city, words);
        var options = markets[city].Where(m => region == "" || region == m.Country ||
            region == m.Region || (m.Country == "us" && m.Region == KeywordWords.UsStateCode(region))).ToArray();
        if (options.Length == 1) return options[0];
        if (options.Select(m => m.Region).Distinct().Count() > 1) return null;
        return options.Where(m => Contains(words, m.Country)).ToArray() is [var one] ? one : null;
    }

    public CityMarket? HeadingMarket(string words) => cities.Find(words) is [var city] ? Resolve(city, words) : null;
    public string[] HeadingAreas(string words) =>
        neighborhoods.Find(cities.Find(words) is [var city] ? Remove(words, city) : words);
    public bool RelevantHeading(string words, CityMarket? market, string[] names)
    {
        if (generic.InHeading(words)) return true;
        if (market == null && names is [var name] && UniqueArea(name)) market = areaMarkets[name].Single();
        if (market == null) return false;
        return Get(new(market, "")).Subjects.InHeading(words) ||
            names.Any(area => Get(new(market, area)).Subjects.InHeading(words));
    }
    // Without a link to a local destination, require the entire topic in at
    // least one heading. A partial match can describe an unrelated service.
    public bool MatchesGuide(SnapshotPage page, CityMarket market, string area) =>
        new[] { page.Title, page.H1 }.Any(heading =>
        {
            var (place, subject) = Parse(Words(heading));
            return place != null && place.Market == market && place.Area == area &&
                subject.Length > 0 && Relevant(place, subject);
        });

    public bool UniqueArea(string name) => areaMarkets[name].Count() == 1;

    // Publisher names often append the branch or the business category. Use the
    // first two words as a conservative hint when filtering generated phrases.
    private static string BrandPrefix(string brand)
    {
        var words = Words(brand).Split(' ');
        return words.Length >= 2 ? $"{words[0]} {words[1]}" : "";
    }

    public LocalIntentEvidence Evidence(CityMarket market, string name, IEnumerable<StoreSite> candidates)
    {
        var key = Key(market);
        var place = new Place(key, Words(name));
        var local = Get(place);
        var brands = candidates.Select(s => BrandPrefix(s.Brand)).ToHashSet();
        var opportunity = brands.Count == 0 ? "Low" : local.Queries.Any(q => q.Clicks > 0 || q.Impressions > 0)
            ? "High" : local.Targets.Count > 0 ? "Medium" : "Low";
        var city = $"{key.City} {key.Region}";
        if (markets[key.City].Count(m => m.Region == key.Region) > 1) city += $" {key.Country}";
        var label = place.Area.Length > 0 ? $"{place.Area} {city}" : city;
        var suggestions = nearby.Select(item => (item.Key, Phrase: item.Value.Replace("near me", $"near {label}")));
        if (place.Area.Length > 0)
        {
            var fromCity = Get(place with { Area = "" }).Templates.Select(t =>
                (t.Key, Phrase: $"{t.Value} near {place.Area}"));
            suggestions = fromCity.Concat(suggestions);
        }
        var applicable = suggestions.Where(s => !brandPrefixes.Contains(BrandPrefix(s.Phrase))
            || brands.Contains(BrandPrefix(s.Phrase))).DistinctBy(s => s.Key).Select(s => s.Phrase);
        var url = "/locations/" + string.Join('/', new[] { key.Country, key.Region, key.City, place.Area }
            .Where(p => p.Length > 0).Select(p => Uri.EscapeDataString(p.Replace(' ', '-')))) + "/";
        return new(opportunity, local.Targets.ToArray(),
            applicable.Except(local.Targets, StringComparer.OrdinalIgnoreCase).ToArray(), url, local.Queries.ToArray());
    }

    public static string QuerySource(RunSnapshot run)
    {
        if (!run.GscImported) return "";
        var gsc = run.Gsc;
        var period = gsc is { StartDate.Length: > 0, EndDate.Length: > 0 }
            ? $"{gsc.StartDate} to {gsc.EndDate}" : "window unavailable";
        return $"GSC {gsc?.Source} {period}. Saved rows only, incomplete demand.";
    }
}
