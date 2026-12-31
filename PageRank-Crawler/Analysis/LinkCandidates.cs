using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Analysis;

internal sealed record LinkCandidate(LinkEdit Edit, string Anchor, string Reason, string Evidence, int MainInbound,
    int MainOutbound, double Similarity, double Priority, bool Preferred, string SharedTerms);

internal sealed record LinkCandidates(List<LinkCandidate> Adds, List<LinkCandidate> Removes,
    Dictionary<string, double> Weights, string Basis, int EligibleAdds, int EligibleRemoves, bool Limited);

public static partial class LinkSuggester
{
    private static readonly HashSet<string> Generic = ["home", "page", "site", "here", "more", "learn", "read",
        "how", "what", "when", "from", "your", "you", "can", "use", "using", "our", "this", "that", "are",
        "get", "about", "help", "support", "contact", "terms", "privacy", "policy", "blog", "news", "login",
        "guide", "tutorial", "documentation", "docs", "overview", "start", "now", "best", "top", "why"];

    // Ignore generic title language only for heading overlap. A mapped phrase in a
    // saved passage remains independent evidence even when it contains these words.
    private static readonly HashSet<string> GenericHeading = ["app", "application", "changelog", "auto",
        "automatic", "automated", "fast", "faster", "new", "update", "release", "version", "latest", "better"];

    // Crawl-time Suggest preserves the historical snapshot field. Replay uses the current
    // search plan and observed routes, including when no crawl keywords were configured.
    internal static LinkCandidates Candidates(RunSnapshot run, SearchInputs inputs, SimulationGraph graph)
    {
        var pages = graph.Graph.Pages.ToDictionary(p => p.Url);
        var topics = graph.Topics;
        var before = graph.Before;
        var main = graph.Graph.Links.Where(l => l.Region == "main").ToArray();
        var inbound = main.ToLookup(l => l.To);
        var outbound = main.ToLookup(l => l.From);
        var neighbors = pages.Keys.ToDictionary(url => url, url =>
            inbound[url].Select(l => l.From).Concat(outbound[url].Select(l => l.To)).ToHashSet());
        var ambiguous = run.Duplicates.SelectMany(d => new[] { d.Url, d.OtherUrl }).ToHashSet();
        var brands = inputs.Brands.SelectMany(TextTokens.Tokenize).ToHashSet();
        if (Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var site)) brands.UnionWith(TextTokens.Tokenize(site.Host));
        HashSet<string> Terms(string value) => KeywordWords.OfKeyword(value).Where(t => t.Length >= 3 &&
            t.Any(char.IsLetter) && !KeywordWords.IsStopWord(t) && !Generic.Contains(t) && !brands.Contains(t)).ToHashSet();

        var headings = pages.Values.ToDictionary(p => p.Url, p =>
            Terms(p.Title + " " + p.H1).Except(GenericHeading).ToHashSet());
        var byTerm = headings.SelectMany(page => page.Value.Select(term => (term, page.Key)))
            .ToLookup(x => x.term, x => x.Key);
        var targets = inputs.Targets.OrderBy(t => t.Key, StringComparer.Ordinal)
            .ToDictionary(t => LocalKeywords.Words(t.Key), t => Resolve(t.Value));
        var preferred = targets.Values.Concat(inputs.PriorityUrls).Where(pages.ContainsKey).ToHashSet();
        var saved = run.KeywordHits.Where(h => pages.ContainsKey(h.Url)).ToArray();
        var body = saved.Where(h => h.BodyCount > 0).ToLookup(h => h.Url);
        var inferred = saved.Where(h => h.TitleHits > 0 || h.H1Hits > 0)
            .GroupBy(h => LocalKeywords.Words(h.Keyword))
            .Where(g => !targets.ContainsKey(g.Key) && g.Select(h => h.Url).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Url);
        var evidence = SnapshotEvidence.For(run);
        var samples = pages.Values.ToDictionary(p => p.Url, p =>
            SiteDiagnostics.Effective(evidence.Document(p))?.Regions
                .Where(r => r.Name is "main" or "article" or "role=main" or "p")
                .Select(r => LocalKeywords.Words(r.Value)).Where(v => v.Length > 0).Distinct().ToArray() ?? []);
        var boilerplate = samples.Values.SelectMany(v => v).GroupBy(v => v)
            .Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
        var choices = new Dictionary<(string From, string To), LinkCandidate>();
        const int maxPairs = 100_000;
        var inspected = 0;
        foreach (var from in graph.Sources.Where(before.Depth.ContainsKey).Order(StringComparer.Ordinal))
        {
            if (Utility(from)) continue;
            // Paragraphs also occur within saved main/article samples. Remove the repeated
            // text there too, keeping other genuine mentions on those pages.
            var repeated = samples[from].Where(boilerplate.Contains).OrderByDescending(v => v.Length).ToArray();
            var regions = samples[from].Where(v => !boilerplate.Contains(v))
                .Select(v => repeated.Aggregate(v, (text, template) =>
                    template.Length < 15 ? text : text.Replace(template, "  ", StringComparison.Ordinal)))
                .OrderBy(v => v.Length).ThenBy(v => v, StringComparer.Ordinal).ToArray();
            var sourceTerms = headings[from];
            var mentions = body[from].GroupBy(h => LocalKeywords.Words(h.Keyword))
                .ToDictionary(g => g.Key, g => g.Max(h => h.BodyCount));
            foreach (var query in mentions.Keys.Concat(targets.Keys).Distinct().Order(StringComparer.Ordinal))
            {
                if (++inspected > maxPairs) break;
                var to = targets.GetValueOrDefault(query) ?? inferred.GetValueOrDefault(query);
                if (to == null || !pages.ContainsKey(to) || Terms(query).Count == 0) continue;
                var passage = regions.FirstOrDefault(r => LocalKeywords.Contains(r, query));
                var hits = mentions.GetValueOrDefault(query);
                if (passage == null && (hits == 0 || samples[from].Length > 0)) continue;
                Consider(to, query, passage == null ? $"Visible body matches {hits}. Verify placement." :
                    "Main or paragraph sample — " + Excerpt(passage, query), passage == null ? 3 : 5,
                    targets.ContainsKey(query) ? "Mapped query" : "One title/H1 match");
            }

            // Require specific lexical evidence even for nodes with identical link neighborhoods.
            foreach (var to in sourceTerms.Order(StringComparer.Ordinal).SelectMany(t => byTerm[t]).Distinct()
                .OrderByDescending(preferred.Contains).ThenBy(url => url, StringComparer.Ordinal))
            {
                if (++inspected > maxPairs) break;
                var shared = sourceTerms.Intersect(headings[to]).ToArray();
                // A two-term topic can point to its own overview. For a more specific
                // destination, also require a third term or a shared editorial neighbor.
                if (shared.Length < 2 || (headings[to].Count > 2 && shared.Length < 3 &&
                    !neighbors[from].Overlaps(neighbors[to]))) continue;
                // A recurring topic alone cannot justify one platform's tutorial on a
                // different platform. Require a distinguishing destination term too.
                var rarest = headings[to].Min(t => byTerm[t].Count());
                if (headings[to].Count > 2 && shared.All(t => byTerm[t].Count() > Math.Max(2, rarest * 2))) continue;
                if (pages.Count > 6 && !preferred.Contains(to) &&
                    shared.All(t => byTerm[t].Count() * 5 > pages.Count)) continue;
                var page = pages[to];
                var anchor = string.IsNullOrWhiteSpace(page.H1) ? page.Title : page.H1;
                var phrase = LocalKeywords.Words(anchor);
                if (phrase == "" || targets.TryGetValue(phrase, out var mapped) && mapped != to) continue;
                Consider(to, anchor, "Shared title/H1 terms. Check for a natural placement.", 1, "Topic overlap");
            }
            if (inspected > maxPairs) break;

            void Consider(string to, string anchor, string evidence, int relevance, string why)
            {
                var edit = new LinkEdit("add", from, to);
                if (graph.Problem(edit) != null || to == graph.Start || ambiguous.Contains(to) || Utility(to)) return;
                var candidate = Describe(edit, anchor, why, evidence, relevance);
                var pair = (from, to);
                if (!choices.TryGetValue(pair, out var old) || candidate.Priority > old.Priority)
                    choices[pair] = candidate;
            }
        }

        // Give different destinations a turn before filling the rest of the shortlist.
        var diverse = Ordered(choices.Values).GroupBy(c => c.Edit.To)
            .SelectMany(g => g.Select((row, index) => (row, index))).OrderBy(x => x.index)
            .Take(50).Select(x => x.row);
        var adds = Ordered(diverse).ToList();
        var removable = main.Where(l => before.Depth.ContainsKey(l.From) && !graph.AliasPairs.Contains((l.From, l.To))).ToArray();
        var removes = Ordered(removable.Select(l => Describe(new("remove", l.From, l.To), l.AnchorText,
            "Stress test only", "All placements of this followed pair. Check Link Detail before removal.", 0))).Take(50).ToList();
        var fallback = preferred.Count == 0 && inputs.Targets.Count == 0 && inputs.PriorityUrls.Length == 0;
        if (fallback) preferred.UnionWith(adds.Select(a => a.Edit.To));
        var weights = preferred.Order(StringComparer.Ordinal).ToDictionary(url => url, url =>
        {
            var p = pages[url];
            return p.HasSearchPerformanceRow == true && double.IsFinite(p.Impressions) && p.Impressions > 0
                ? 1 + Math.Log(1 + p.Impressions) : 1;
        });
        var total = weights.Values.Sum();
        foreach (var key in weights.Keys) weights[key] /= total;
        var basis = weights.Count == 0 ? "No eligible preferred pages" :
            fallback ? "Inferred addition destinations" : "Eligible mapped targets and priorities";
        return new(adds, removes, weights, basis, choices.Count, removable.Length, inspected > maxPairs);

        string Resolve(string url)
        {
            url = inputs.Redirects.GetValueOrDefault(url, url);
            if (inputs.Baseline != null && Uri.TryCreate(inputs.Baseline.StartUrl, UriKind.Absolute, out var old) &&
                Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var current) &&
                url.StartsWith(old.GetLeftPart(UriPartial.Authority) + "/", StringComparison.Ordinal))
                return current.GetLeftPart(UriPartial.Authority) + url[old.GetLeftPart(UriPartial.Authority).Length..];
            return url;
        }

        LinkCandidate Describe(LinkEdit edit, string anchor, string reason, string evidence, int relevance)
        {
            var from = edit.From;
            var to = edit.To;
            var common = neighbors[from].Intersect(neighbors[to]).Count();
            var similarity = (double)common / Math.Max(1, neighbors[from].Count + neighbors[to].Count - common);
            var degree = inbound[to].Count();
            var same = topics[from] == topics[to];
            var weak = !before.Depth.ContainsKey(to) ? "unreached" : degree <= 1 ? "few main links" : "reachable";
            var score = relevance + similarity + (same ? 1 : 0) + (preferred.Contains(to) ? 5 : 0) +
                (before.Depth.ContainsKey(to) ? 0 : 2) + 1d / (degree + 1) + before.Rank[from];
            return new(edit, anchor, $"{reason} · {weak} · {(same ? "same" : "different")} topic",
                evidence, degree, outbound[from].Count(), similarity, score, preferred.Contains(to),
                string.Join(", ", headings[from].Intersect(headings[to]).Order(StringComparer.Ordinal)));
        }

        static IEnumerable<LinkCandidate> Ordered(IEnumerable<LinkCandidate> rows) => rows.OrderByDescending(r => r.Priority)
            .ThenBy(r => r.Edit.From, StringComparer.Ordinal).ThenBy(r => r.Edit.To, StringComparer.Ordinal);

        static bool Utility(string url)
        {
            var path = new Uri(url).AbsolutePath.Trim('/').Split('/').Select(LocalKeywords.Words).ToArray();
            return path.Any(segment => segment is "legal" or "trust" or "trust center" or "trust centre"
                    or "dpa" or "data processing agreement" or "data processing addendum")
                || path[^1] is "contact" or "contact us" or "privacy" or "privacy policy" or "terms" or "terms of service"
                    or "terms and conditions" or "cookie policy" or "cookies" or "login" or "sign in" or "register"
                    or "support" or "sign up" or "unsubscribe" or "sitemap" or "search";
        }

        static string Excerpt(string text, string query)
        {
            var start = Math.Max(0, text.IndexOf(query, StringComparison.Ordinal) - 50);
            return text.Substring(start, Math.Min(150, text.Length - start));
        }
    }
}
