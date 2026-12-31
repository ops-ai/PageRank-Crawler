using PageRank_Crawler.Analysis;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Imports;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal static class SignalChecks
{
    private const string Loss = "rendered-content-loss";
    private const string Robots = "rendered-noindex-change";
    private const string Description = "repeated-description";
    private const string Language = "hreflang-return-link";
    private const string Crux = "poor-crux";
    private const string Doorway = "location-doorway-review";

    internal static IReadOnlyList<Finding> Build(RunSnapshot run)
    {
        var evidence = SnapshotEvidence.For(run);
        var pages = run.Pages.Where(Captured).ToDictionary(p => p.Url);
        var rows = new List<FindingEvidence>();
        foreach (var page in pages.Values)
        {
            var template = page.Diagnostics?.Template is { Length: > 0 } t ? t : page.Url;
            if (CanRecheck(Loss, page, evidence) && page.RawWordCount >= 100 && page.WordCount <= page.RawWordCount / 4)
                rows.Add(Row(page, Loss, template, $"Raw HTML {page.RawWordCount} words → rendered {page.WordCount} words",
                    "HTML and browser word counts", "Hidden navigation and deferred content can explain a difference. Verify the main copy."));

            if (CanRecheck(Robots, page, evidence) && PageExtractor.HasDirective(page.RawMetaRobots, "noindex") !=
                PageExtractor.HasDirective(page.MetaRobots, "noindex"))
                rows.Add(Row(page, Robots, template,
                    $"Raw HTML [{page.RawMetaRobots}] → rendered [{page.MetaRobots}]",
                    "Robots meta tags", "A blank tag means no captured directive. Confirm the intended audience and HTTP headers."));

            if (CanRecheck(Description, page, evidence))
                rows.Add(Row(page, Description, Normalize(page.MetaDescription), page.MetaDescription,
                    "Meta description", "Shared copy can be intentional. Search snippets can differ."));

            if (CanRecheck(Language, page, evidence))
                foreach (var edge in page.Diagnostics!.Alternates
                    .Where(a => a.State == "return link not observed" && !string.IsNullOrWhiteSpace(a.Language))
                    .DistinctBy(a => (a.Target, a.Language)))
                {
                    if (edge.Target == page.Url || !pages.TryGetValue(edge.Target, out var other) ||
                        !CanRecheck(Language, other, evidence) || evidence.Study(other).Any(r => r.Kind == "alternate" && r.Subject == page.Url) ||
                        !evidence.Study(page).Any(r => r.Kind == "alternate" && r.Subject == edge.Target &&
                            r.Values.GetValueOrDefault("language") == edge.Language &&
                            r.Source is "raw HTML" or "rendered DOM")) continue;
                    rows.Add(Row(page, Language, edge.Target, $"{edge.Language} alternate lacks an observed return link",
                        "HTML hreflang and captured alternates", "Additional sitemap or header annotations may exist.", edge.Target));
                }
        }

        foreach (var record in run.OptionalImports?.Crux ?? [])
        {
            if (!Exact(record) || !pages.ContainsKey(record.Page)) continue;
            foreach (var (metric, value, limit, unit) in Metrics(record))
            {
                if (value is not { } measured || measured <= limit) continue;
                rows.Add(new(Crux, $"{record.FormFactor} {metric}", record.Page, null, null,
                    FormattableString.Invariant($"{metric} p75 {measured}{unit} exceeds {limit}{unit}"),
                    FormattableString.Invariant($"CrUX URL {record.FormFactor} {record.PeriodStart:yyyy-MM-dd}–{record.PeriodEnd:yyyy-MM-dd}"),
                    "Field data for this device and period only. The cause needs profiling.",
                    End(record), Citation: "https://web.dev/articles/defining-core-web-vitals-thresholds"));
            }
        }

        foreach (var cluster in pages.Values.Select(page => Location(page, evidence)).OfType<LocalPage>()
                     .Where(p => p.Funnel != null).GroupBy(p => (p.Subject, p.Main, p.Body, p.Funnel)))
        {
            // A common template, city or checkout is insufficient. The complete visible copy
            // and main region must be interchangeable for the same verified physical site.
            if (cluster.Select(p => p.Page.Url.TrimEnd('/')).Distinct().Count() < 2) continue;
            foreach (var local in cluster)
                rows.Add(Row(local.Page, Doorway, local.Subject,
                    $"{cluster.Count()} pages for one store. Matching visible text and a single main link destination. No distinct address, hours or route observed.",
                    "Owner inventory, address markup, rendered text and main links",
                    "Review interactive features and local intent manually. This cannot establish a policy violation.", local.Funnel));
        }

        return rows.GroupBy(r => (r.Check, r.Subject))
            .Where(g => g.Key.Check != Description || g.Count() >= 2)
            .Select(g =>
            {
                var (action, reason) = Advice(g.Key.Check);
                return new Finding("", g.Key.Check, g.Key.Subject, WorkList.Review, action, reason,
                    g.OrderBy(r => r.PageUrl, StringComparer.Ordinal).ToArray());
            }).ToArray();

        FindingEvidence Row(SnapshotPage page, string check, string subject, string value, string source,
            string limit, string? target = null)
        {
            var at = page.Http?.StartedAt ?? default;
            if (at == default) at = run.CrawledAt;
            return new(check, subject, page.Url, null, target, value, source, limit, at == default ? null : at);
        }
    }

    private static (string Action, string Reason) Advice(string family) => family switch
    {
        Loss => ("Compare the main copy before and after scripts run on mobile.",
            "The browser word count is at least 75% below the HTML count on a page with 100 or more raw words."),
        Robots => ("Confirm indexing intent and align the initial and rendered robots tags.",
            "The noindex directive changes during rendering."),
        Description => ("Compare the page purposes and tailor descriptions where they differ.",
            "Multiple indexable pages use the same meta description."),
        Language => ("Check the language pair and add the return annotation if both versions should be linked.",
            "The destination has no observed return annotation for the referring version."),
        Crux => ("Profile the affected device and metric, then check a later CrUX period.",
            "URL-level Core Web Vitals reached the poor range for this device."),
        Doorway => ("Review the location pages for doorway risk. Check for a distinct local task before consolidating.",
            "Interchangeable pages for one store lead to the same generic destination."),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    private static bool Captured(SnapshotPage page) =>
        page is { StatusCode: 200, RobotsAllowed: true, GscOnly: false, Error: "", Url.Length: > 0 } &&
        (page.FinalUrl == "" || page.FinalUrl == page.Url);

    internal static bool CanRecheck(string family, SnapshotPage page, SnapshotEvidence? evidence = null)
    {
        var document = evidence?.Document(page) ?? page.Document;
        var study = evidence?.Study(page) ?? page.Study;
        if (!Captured(page) || page.Http is not { Status: 200, BodyTruncated: false, TextTruncated: false } ||
            document is not { Raw: { } raw, Rendered: { } rendered } doc || doc.BrowserUrl != page.Url)
            return false;

        return family switch
        {
            Loss => page.Indexable && doc.TokenComparisonPartial == false && page.RawWordCount >= 0 &&
                page.WordCount >= 0 && page.Diagnostics?.Measures?.GetValueOrDefault("visibleTextUtf16Length", -1) >= 0,
            Robots => page.RawMetaRobots != null && page.MetaRobots != null &&
                !PageExtractor.HasDirective(page.XRobotsTag, "noindex"),
            Description => page.Indexable && rendered.DescriptionCaptureTruncated == false &&
                !string.IsNullOrWhiteSpace(page.MetaDescription),
            Language => page.Indexable && !raw.SampleLimitReached && !rendered.SampleLimitReached &&
                page.Diagnostics?.Alternates?.All(a => a?.Target is { Length: > 0 } && a.State is "reciprocal" or "return link not observed" or "unobserved") == true &&
                study.All(r => r?.Values != null) == true,
            Doorway => page.Indexable && !page.CanonicalDiffers && page.Canonical == page.Url &&
                doc.TokenComparisonPartial == false && !raw.SampleLimitReached && !rendered.SampleLimitReached &&
                OptionalImports.WebUrl(page.Url) is { Query: "", Fragment: "" },
            _ => false
        };
    }

    private static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    private static bool Exact(CruxObservation row) =>
        row is { Scope: "URL", FormFactor: "PHONE" or "DESKTOP" } && row.PeriodStart != default &&
        row.PeriodEnd >= row.PeriodStart && OptionalImports.WebUrl(row.Page) is { Fragment: "" } url &&
        OptionalImports.UrlKey(url) == row.Subject;

    private static DateTimeOffset End(CruxObservation row) =>
        new(row.PeriodEnd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    private static IEnumerable<(string Metric, decimal? Value, decimal Limit, string Unit)> Metrics(CruxObservation row)
    {
        yield return ("LCP", row.LcpP75Ms, 4000, " ms");
        yield return ("INP", row.InpP75Ms, 500, " ms");
        yield return ("CLS", row.ClsP75, 0.25m, "");
    }

    internal static IEnumerable<(string Page, string Subject, DateTimeOffset End, bool Poor)> CruxPeriods(RunSnapshot run)
    {
        foreach (var row in run.OptionalImports?.Crux ?? [])
            if (Exact(row))
                foreach (var metric in Metrics(row))
                    if (metric.Value >= 0)
                        yield return (row.Page, $"{row.FormFactor} {metric.Metric}", End(row), metric.Value > metric.Limit);
    }

    internal static bool CanRecheckCrux(RunSnapshot run, FindingEvidence previous, bool later) =>
        previous.ObservedAt is { } at && run.OptionalImports?.Crux?.Any(row => Exact(row) &&
            row.Page == previous.PageUrl && (later ? End(row) > at : End(row) < at) &&
            Metrics(row).Any(m => m.Value >= 0 && $"{row.FormFactor} {m.Metric}" == previous.Subject)) == true;

    private sealed record LocalPage(SnapshotPage Page, string Subject, string Main, string Body, string? Funnel);

    internal static bool CanRecheckLocation(SnapshotPage page, string subject, SnapshotEvidence? evidence = null) =>
        Location(page, evidence)?.Subject == subject;

    private static LocalPage? Location(SnapshotPage page, SnapshotEvidence? evidence = null)
    {
        var study = evidence?.Study(page) ?? page.Study;
        if (!CanRecheck(Doorway, page, evidence) ||
            study.Any(r => r?.Values == null || r.Kind == null) || page.Diagnostics?.TextSample is not { Length: > 0 } body ||
            page.Diagnostics.Measures?.GetValueOrDefault("visibleTextUtf16Length") != body.Length)
            return null;

        var owners = study.Where(r => r.Kind == "owner").ToArray();
        if (owners.Length != 1 || owners[0].Subject != page.Url || owners[0].Source != "owner location inventory" ||
            owners[0].Values.GetValueOrDefault("active") != "true") return null;
        var owner = owners[0].Values;
        var addresses = study.Where(r => r.Kind == "address").Select(r => r.Values).ToArray();
        var markets = addresses.Select(a => (a.GetValueOrDefault("locality"), a.GetValueOrDefault("region"),
            a.GetValueOrDefault("countryCode"))).Distinct().ToArray();
        if (markets.Length != 1) return null;
        var (city, region, country) = markets[0];
        var fields = new[] { owner.GetValueOrDefault("brandId"), owner.GetValueOrDefault("locationId"), city, region, country };
        if (fields.Any(f => string.IsNullOrWhiteSpace(f) || f.Contains('|'))) return null;
        var market = Normalize($"{city}, {region}, {country}");
        var subject = $"{fields[0]} | {fields[1]} | {market}";

        var rendered = (evidence?.Document(page) ?? page.Document)!.Rendered!;
        var mains = rendered.Regions?.Where(r => r?.Name is "main" or "role=main").ToArray();
        if (mains is not [{ Value: { Length: > 0 and < 1024 } main }] ||
            !body.Contains(main, StringComparison.Ordinal) || rendered.Anchors is not { Count: > 0 } anchors ||
            anchors.Any(a => string.IsNullOrWhiteSpace(a?.Href) || string.IsNullOrWhiteSpace(a.Region))) return null;

        // Keep measured counterexamples for rechecks without suppressing a separate matching pair.
        var links = anchors.Where(a => a.Region == "main").ToArray();
        if (links.Length == 0) return null;
        var destinations = links.Select(a => a.Href).Distinct().ToArray();
        var funnel = destinations.Length == 1 && OptionalImports.WebUrl(destinations[0]) is { Query: "", Fragment: "" } url &&
            url.AbsolutePath.TrimEnd('/') is "/checkout" or "/signup" or "/join" or "/locations" &&
            url.AbsoluteUri != page.Url && links.All(a => a.TextByteLength > 0 && !string.IsNullOrWhiteSpace(a.Text) &&
                main.Contains(a.Text, StringComparison.Ordinal))
            ? destinations[0] : null;
        if (addresses.Any(a => a.ContainsKey("street") || a.ContainsKey("postalCode")) ||
            study.Any(r => r.Kind is "locationGeo" or "geo" or "hours" or "phone" or "reservation" or "offer" ||
                r.Values.ContainsKey("hoursSource")) ||
            rendered.Embedded is not { Count: 0 } ||
            !OnlyGenericCopy(body, market))
            funnel = null;
        return new(page, subject, Normalize(main), Normalize(body), funnel);
    }

    // Recognize only simple English invitations plus the market name. Unknown copy could
    // describe a local benefit, so absence of a few service keywords is insufficient.
    private static bool OnlyGenericCopy(string body, string market)
    {
        var place = TextTokens.Tokenize(market);
        var words = TextTokens.Tokenize(body);
        // Accept a generic "find a <category> in <market>" invitation across industries.
        if (words is ["find", "a", var category, "in" or "near", var city, ..] &&
            category.All(char.IsLetter) && place.Contains(city)) words.RemoveAt(2);
        return words.Count > 0 && words.All(word => place.Contains(word) || word is
            "a" or "the" or "our" or "your" or "us" or "in" or "near" or "at" or "to" or "you" or
            "find" or "choose" or "visit" or "get" or "buy" or "join" or "sign" or "up" or "now" or "today" or
            "locations" or "location" or "membership" or "checkout" or "home" or "menu" or "login");
    }
}
