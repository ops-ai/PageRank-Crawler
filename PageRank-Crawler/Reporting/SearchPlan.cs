using System.Globalization;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record SearchOpportunity(string Query, string Brand, string BrandReason, string Priority,
    GscQueryRow? Current, GscQueryRow? Previous, double? ClickChange, double? PositionChange,
    IReadOnlyList<GscQueryRow> Pages, IReadOnlyList<GscQueryRow> PreviousPages,
    bool Competition, string TargetUrl, string TargetReason, string Alignment, string NextStep);

internal static class SearchPlan
{
    internal static IReadOnlyList<SearchOpportunity> Build(RunSnapshot run, IReadOnlyCollection<string> brands,
        IReadOnlyDictionary<string, string> targets, IReadOnlyCollection<string>? ambiguousBrands = null,
        RunSnapshot? candidate = null)
    {
        var aliases = Phrases(brands);
        var ambiguous = Phrases(ambiguousBrands ?? []);
        var manual = targets.ToLookup(t => LocalKeywords.Words(t.Key), t => t.Value);
        var candidates = Candidates(candidate ?? run);
        var baselineOrigin = Origin(run);
        var candidateOrigin = Origin(candidate);
        var csv = run.Gsc?.Csv;
        var verifyScope = csv != null && csv.Filter("Search type")?.Trim().ToLowerInvariant() is not ("web" or "web (text-based)");
        var comparable = Comparable(run.Gsc);

        // Preserve GSC's exact query keys across windows. Only editorial matches use normalized words.
        // A page impression is not a property impression, even when just one URL was returned.
        var current = run.PropertyQueries.Concat(run.Queries).Where(r => r.Page.Length == 0).ToLookup(r => r.Query);
        var previous = run.PreviousPropertyQueries.ToLookup(r => r.Query);
        var currentPairs = Pairs(run.Queries);
        var previousPairs = Pairs(run.PreviousQueries);
        var queries = current.Select(g => g.Key).Concat(currentPairs.Select(g => g.Key))
            .Concat(previous.Select(g => g.Key)).Concat(previousPairs.Select(g => g.Key)).Distinct().ToList();
        var observed = queries.Select(LocalKeywords.Words).ToHashSet();
        queries.AddRange(targets.Keys.Where(k => observed.Add(LocalKeywords.Words(k))));

        var plan = new List<SearchOpportunity>(queries.Count);
        foreach (var query in queries)
        {
            var words = LocalKeywords.Words(query);
            var (brand, reason) = Classify(words, aliases, ambiguous);
            var (target, evidence) = Target(manual[words], candidates[words]);
            var pages = Sort(currentPairs[query]);
            var priorPages = Sort(previousPairs[query]);
            var competition = pages.Any(p => p.Page != pages[0].Page);
            var (alignment, mismatch) = Alignment(pages, target, baselineOrigin, candidateOrigin);

            // A duplicate property key has no defensible total. Preserve current rows without inferring a change.
            var rows = current[query].ToArray();
            var older = previous[query].Take(2).ToArray();
            var prior = older.Length == 1 ? older[0] : null;
            var duplicate = rows.Length > 1 || older.Length > 1;
            foreach (var row in rows.DefaultIfEmpty())
            {
                var compare = comparable && !duplicate && row != null && prior != null;
                var (priority, action) = Recommend(row ?? pages.FirstOrDefault(), prior != null || priorPages.Length > 0);
                if (duplicate) (priority, action) = ("Verify coverage", "Review duplicate property rows before comparing metrics.");
                else if (verifyScope && row != null) (priority, action) = ("Verify coverage", "Confirm the CSV search type or export Web results.");
                else if (row == null && pages.Length > 0) priority += " (page only)";
                var next = new List<string>();
                if (brand == "Unknown") next.Add("Review brand phrases.");
                if (pages.Length == 0 && row != null) next.Add("Get query and page pairs from the API.");
                if (competition) next.Add("Compare search intent across the observed pages.");
                if (target == "") next.Add("Choose one destination for this intent.");
                else if (mismatch)
                    next.Add("Check the landing page and planned target before changing links or redirects.");
                next.Add(action);
                plan.Add(new(query, brand, reason, priority, row, prior,
                    compare ? row!.Clicks - prior!.Clicks : null,
                    compare && row!.Position >= 1 && prior!.Position >= 1 ? row.Position - prior.Position : null,
                    pages, priorPages, competition, target, evidence, alignment, string.Join(' ', next)));
            }
        }

        return plan.OrderBy(r => r.Brand switch { "Unbranded" => 0, "Unknown" => 1, _ => 2 })
            .ThenByDescending(r => r.Current?.Impressions ?? r.Pages.FirstOrDefault()?.Impressions)
            .ThenBy(r => r.Query, StringComparer.Ordinal).ToArray();

        ILookup<string, GscQueryRow> Pairs(IEnumerable<GscQueryRow> rows) =>
            rows.Where(r => csv == null && r.Page.Length > 0).ToLookup(r => r.Query);
    }

    private static string? Origin(RunSnapshot? run) =>
        Uri.TryCreate(run?.StartUrl, UriKind.Absolute, out var url) && url.Scheme is "https" or "http"
            ? url.GetLeftPart(UriPartial.Authority) : null;

    private static (string Label, bool Mismatch) Alignment(GscQueryRow[] pages, string target,
        string? baselineOrigin, string? candidateOrigin)
    {
        if (pages.Length == 0) return ("Unknown landing page", false);
        if (target == "") return ("Unknown target", false);
        // Compare the candidate's path only across this exact pair of crawl origins.
        // The report must retain both physical URLs, including path case, slash and query.
        var compared = target;
        if (baselineOrigin != null && candidateOrigin != null && baselineOrigin != candidateOrigin &&
            Uri.TryCreate(target, UriKind.Absolute, out var url) && url.GetLeftPart(UriPartial.Authority) == candidateOrigin)
            compared = baselineOrigin + url.PathAndQuery;
        var match = pages.FirstOrDefault(p => p.Page == compared);
        if (match == null) return ("Mismatch – target absent from returned pages", true);

        // URL order only stabilizes the display. It cannot establish which page led.
        bool Tied(GscQueryRow page) => page.Impressions == pages[0].Impressions && page.Clicks == pages[0].Clicks;
        if (!Tied(match)) return ("Mismatch – another page leads", true);
        if (pages.Any(p => p.Page != compared && Tied(p)))
            return (compared == target ? "Target tied for lead" : "Target path tied for lead", false);
        return (compared == target ? "Leading page matches" : "Leading path matches", false);
    }

    private static bool Comparable(GscSummary? gsc)
    {
        static bool Date(string value, out DateOnly date) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

        return gsc is { Csv: null } && Date(gsc.StartDate, out var start) && Date(gsc.EndDate, out var end)
            && Date(gsc.PreviousStartDate, out var earlier) && Date(gsc.PreviousEndDate, out var last)
            && end >= start && last.DayNumber + 1 == start.DayNumber
            && end.DayNumber - start.DayNumber == last.DayNumber - earlier.DayNumber;
    }

    private static GscQueryRow[] Sort(IEnumerable<GscQueryRow> rows) =>
        rows.OrderByDescending(r => r.Impressions).ThenByDescending(r => r.Clicks)
            .ThenBy(r => r.Page, StringComparer.Ordinal).ToArray();

    private static string[] Phrases(IEnumerable<string> phrases) =>
        phrases.Select(LocalKeywords.Words).Where(p => p != "").Distinct().OrderByDescending(p => p.Length).ToArray();

    private static (string Brand, string Reason) Classify(string words, string[] brands, string[] ambiguous)
    {
        if (words == "") return ("Unknown", "No searchable words");
        var match = brands.FirstOrDefault(phrase => LocalKeywords.Contains(words, phrase));
        var uncertain = ambiguous.FirstOrDefault(phrase => LocalKeywords.Contains(words, phrase));
        if (uncertain != null && (match == null || match == uncertain || !LocalKeywords.Contains(match, uncertain)))
            return ("Unknown", $"Ambiguous phrase “{uncertain}”");
        if (match != null) return ("Branded", $"Matched “{match}”");
        return brands.Length == 0 ? ("Unknown", "No brand phrases supplied")
            : ("Unbranded", "No configured brand phrase matched");
    }

    private static ILookup<string, string> Candidates(RunSnapshot run)
    {
        var eligible = run.Pages.Where(p => p is { Indexable: true, GscOnly: false, StatusCode: 200 })
            .Select(p => p.Url).ToHashSet();
        return run.KeywordHits.Where(h => (h.TitleHits > 0 || h.H1Hits > 0 || h.UrlHits > 0) && eligible.Contains(h.Url))
            .ToLookup(h => LocalKeywords.Words(h.Keyword), h => h.Url);
    }

    private static (string Url, string Reason) Target(IEnumerable<string> manual, IEnumerable<string> candidates)
    {
        var overrides = manual.Distinct().Take(2).ToArray();
        if (overrides.Length > 1) return ("", "Conflicting manual targets");
        if (overrides.Length == 1) return (overrides[0], "Manual target");
        return candidates.Distinct().ToArray() switch
        {
            [var url] => (url, "One indexable title, H1 or URL match for the configured keyword"),
            [] => ("", "No indexable keyword target recorded"),
            var many => ("", $"{many.Length} indexable keyword matches. Review intent before choosing.")
        };
    }

    private static (string Priority, string Action) Recommend(GscQueryRow? row, bool previous) => row switch
    {
        null when previous => ("Verify coverage", "Check the current window and import limits before assuming lost traffic."),
        null => ("Establish baseline", "Capture a prelaunch query baseline and check the proposed URL."),
        { Position: < 1 } => ("Verify position", "Check the source for a valid average position."),
        { Position: 1 } => ("Defend #1", "Preserve useful content and links. Check clicks and position after launch."),
        { Position: < 8 } => ("Push for #1", "Check the title, H1 and useful details against the query. Strengthen relevant internal links."),
        { Position: <= 20 } => ("Reach top results", "Review missing answers and add links from relevant pages."),
        _ => ("Build relevance", "Check indexability and whether the page answers this query.")
    };
}
