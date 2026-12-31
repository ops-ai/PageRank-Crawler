using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record LaunchRow(string Check, string Result, string SourceUrl, string TestedUrl,
    string ExpectedUrl, string ObservedUrl, int? Status, string Redirects, int? DestinationStatus,
    string Indexability, string InternalPath, string Hours, string Services, string Directions,
    string Evidence, string NextStep);

internal static class LaunchChecks
{
    internal static IReadOnlyList<LaunchRow> Build(RunSnapshot current, RunSnapshot? baseline,
        IReadOnlyDictionary<string, string> redirects, IReadOnlyCollection<string> priorityUrls)
    {
        var pages = current.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var pageEvidence = SnapshotEvidence.For(current);
        var old = baseline?.Pages.Where(p => (p.Indexable || p.HasSearchPerformanceRow == true &&
                (p.Clicks > 0 || p.Impressions > 0)) && NeighborhoodInputs.Internal(baseline, p.Url))
            .ToDictionary(p => p.Url, StringComparer.Ordinal) ?? [];
        // Paired rows can survive after a URL drops out of the page report. Keep each window
        // as independent coverage evidence, never as extra clicks or impressions for the page.
        var currentPairs = PairedUrls(baseline, baseline?.Queries);
        var previousPairs = PairedUrls(baseline, baseline?.PreviousQueries);
        var gsc = baseline?.Gsc;
        Func<string, string> pathTo = priorityUrls.Count == 0 ? _ => "" : Paths(current, pages);
        var rows = new List<LaunchRow>();
        var before = Origin(baseline);
        var after = Origin(current);

        // Project input URLs only. A real redirect back to production must remain visible.
        string Project(string url) => before != null && after != null && before != after
            && url.StartsWith(before + "/", StringComparison.Ordinal) ? after + url[before.Length..] : url;

        var sources = old.Keys.Concat(currentPairs).Concat(previousPairs).Concat(redirects.Keys);
        foreach (var url in sources.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var prior = old.GetValueOrDefault(url);
            var mapped = redirects.TryGetValue(url, out var target);
            var evidence = mapped ? "Supplied URL map." : "Preserve the baseline URL unless a replacement is supplied.";
            if (prior?.Indexable == true) evidence += " Indexable in baseline.";
            if (prior?.HasSearchPerformanceRow == true)
                evidence += FormattableString.Invariant($" Baseline Search Console recorded {prior.Clicks} clicks and {prior.Impressions} impressions.");
            if (currentPairs.Contains(url))
                evidence += PairEvidence("current", gsc?.StartDate, gsc?.EndDate);
            if (previousPairs.Contains(url))
                evidence += PairEvidence("previous", gsc?.PreviousStartDate, gsc?.PreviousEndDate);
            rows.Add(Check(url, Project(target ?? url), false, evidence));
        }
        if (rows.Count == 0)
            rows.Add(Missing("Old URL", "No mapped or eligible baseline URLs.",
                "Supply a baseline crawl or an old-to-new URL map."));

        foreach (var url in priorityUrls.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            rows.Add(Check(url, Project(url), true,
                "Path requires followed links from crawl start. Rendered samples suggest what to check at this store."));
        if (priorityUrls.Count == 0)
            rows.Add(Missing("Priority store", "No priority store URLs supplied.",
                "Supply the priority store destinations and crawl each one."));
        return rows;

        LaunchRow Check(string source, string expected, bool store, string evidence)
        {
            var tested = Project(source);
            if (tested != source || before != null && before != after)
                evidence += " Cross-origin comparison. Verify production routing and indexing controls after deployment.";
            var page = pages.GetValueOrDefault(tested);
            var status = Status(page);
            var redirect = status is >= 300 and < 400;
            var observed = status == null ? "" : page!.FinalUrl.Length > 0 ? page.FinalUrl : redirect ? "" : tested;
            var destination = pages.GetValueOrDefault(observed);
            var hops = page?.Redirects ?? [];
            var notes = new List<string>();
            var gaps = new List<string>();
            if (page?.RobotsAllowed == false || destination?.RobotsAllowed == false)
                notes.Add("Check robots restrictions, including intentional staging rules.");
            if (status == null || observed == "" || Status(destination) == null)
                gaps.Add("Capture the requested URL and its final response in the same crawl.");
            if (status != null && status != 200 && !redirect)
                notes.Add($"Investigate HTTP {status} at the requested URL.");
            if (observed.Length > 0 && observed != expected)
                notes.Add("Confirm the intended destination and correct the URL map or routing.");
            if (redirect)
            {
                if (status is not (301 or 308) || hops.Count > 1 || observed == tested)
                    notes.Add("Review temporary redirects, loops or chains. Prefer one permanent hop.");
                else if (hops.Count != 1 || hops[0].From != tested || hops[0].To != observed || hops[0].StatusCode != status)
                    gaps.Add("Capture the complete redirect chain.");
            }
            else if (status == 200 && (tested != observed || hops.Count > 0))
                notes.Add("Verify conflicting redirect evidence.");

            var indexability = Indexability(destination, pageEvidence);
            if (indexability == "Unknown" && Status(destination) != null)
                gaps.Add("Recheck the destination with a complete capture.");
            else if (indexability.StartsWith("Review", StringComparison.Ordinal))
                notes.Add("Check the landing page response, robots directives and canonical URL.");

            string path = "", hours = "", services = "", directions = "";
            if (store)
            {
                path = pathTo(tested);
                if (path == "")
                {
                    path = "Unknown — no followed path observed";
                    gaps.Add("Verify crawl coverage and add a direct internal link from a reachable page if needed.");
                }
                (hours, services, directions) = Rendered(page, pageEvidence);
                if (hours == "Unknown" || services == "Unknown" || directions == "Unknown")
                    gaps.Add("Inspect the rendered store page. Missing sample matches cannot establish absence.");
            }

            var result = notes.Count > 0 ? "Review" : gaps.Count > 0 ? "Unknown" : "Observed";
            var next = result == "Observed"
                ? store ? "Verify the hours, services and directions against the store record."
                    : "Verify the page still serves the old URL’s purpose."
                : string.Join(" ", notes.Concat(gaps));
            return new(store ? "Priority store" : "Old URL", result, source, tested, expected, observed, status,
                string.Join("\n", hops.Select(h => $"{h.From} → {h.StatusCode} → {h.To}")),
                Status(destination), indexability, path, hours, services, directions, evidence, next);
        }
    }

    private static HashSet<string> PairedUrls(RunSnapshot? baseline, List<GscQueryRow>? pairs) =>
        baseline == null || baseline.Gsc?.Csv != null || pairs == null ? [] :
            pairs.Where(q => q.Page.Length > 0 && (q.Clicks > 0 || q.Impressions > 0))
                .Select(q => q.Page).Distinct(StringComparer.Ordinal)
                .Where(url => NeighborhoodInputs.Internal(baseline, url)).ToHashSet(StringComparer.Ordinal);

    private static string PairEvidence(string window, string? start, string? end)
    {
        var dates = string.IsNullOrEmpty(start) || string.IsNullOrEmpty(end) ? "" : $" ({start} to {end})";
        return $" Baseline GSC query/page activity in the {window} window{dates}.";
    }

    private static LaunchRow Missing(string check, string reason, string next) =>
        new(check, "Unknown", "", "", "", "", null, "", null, "Unknown", "", "", "", "", reason, next);

    private static string? Origin(RunSnapshot? run) =>
        Uri.TryCreate(run?.StartUrl, UriKind.Absolute, out var url) ? url.GetLeftPart(UriPartial.Authority) : null;

    private static int? Status(SnapshotPage? page) =>
        page is { GscOnly: false, StatusCode: > 0 } ? page.StatusCode : null;

    private static string Indexability(SnapshotPage? page, SnapshotEvidence evidence)
    {
        if (page is { RobotsAllowed: false }) return "Review — robots blocked";
        if (page == null || Status(page) == null) return "Unknown";
        if (page.StatusCode != 200) return $"Review — HTTP {page.StatusCode}";
        if (evidence.Document(page)?.BrowserUrl is { Length: > 0 } url && url != page.Url)
            return $"Review — browser landed at {url}";
        if (page.CanonicalDiffers || page.Canonical.Length > 0 && page.Canonical != page.Url)
            return $"Review — canonical [{page.Canonical}], raw [{page.RawCanonical}]";
        if (PageExtractor.HasDirective(page.RawMetaRobots, "noindex") ||
            PageExtractor.HasDirective(page.MetaRobots, "noindex") || PageExtractor.HasDirective(page.XRobotsTag, "noindex"))
            return "Review — noindex";
        if (!page.Indexable) return "Review — " + (page.IndexableReason.Length == 0 ? "not marked indexable" : page.IndexableReason);
        return page.Error.Length > 0 || page.Http?.BodyTruncated == true ? "Unknown" : "Indexable in crawl";
    }

    // Depth or inbound counts alone cannot demonstrate a path (for example, sitemap seeds).
    private static Func<string, string> Paths(RunSnapshot run, Dictionary<string, SnapshotPage> pages)
    {
        string? Resolve(string url)
        {
            var page = pages.GetValueOrDefault(url);
            if (Status(page) is 301 or 302 or 303 or 307 or 308) page = pages.GetValueOrDefault(page!.FinalUrl);
            return page is { RobotsAllowed: true, GscOnly: false, StatusCode: 200 }
                && NeighborhoodInputs.Internal(run, page.Url) ? page.Url : null;
        }

        if (Resolve(run.StartUrl) is not { } root) return _ => "";
        var previous = new Dictionary<string, (string From, string To)>(StringComparer.Ordinal);
        var links = run.Links.Where(l => !l.External && !l.Nofollow)
            .ToLookup(l => l.From, l => l.To, StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var from))
            foreach (var to in links[from].Distinct().Order(StringComparer.Ordinal))
                if (Resolve(to) is { } target && target != root && previous.TryAdd(target, (from, to)))
                    queue.Enqueue(target);
        return url =>
        {
            if (!previous.ContainsKey(url)) return "";
            var path = new Stack<string>();
            path.Push(url);
            while (previous.TryGetValue(path.Peek(), out var link))
            {
                if (path.Peek() != link.To) path.Push(link.To);
                path.Push(link.From);
            }
            return string.Join(" → ", path);
        };
    }

    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Schedule = new(
        @"\b(?:24/7|open 24 hours|\d{1,2}(?::\d{2})?\s*(?:[ap]\.?m\.?)?\s*(?:[-–—]|to)\s*\d{1,2}(?::\d{2}\s*(?:[ap]\.?m)?|\s*[ap]\.?m))\b", MatchOptions);
    private static readonly Regex Service = new(
        @"\b(?:vacuums?|touchless|tire shine|ceramic coating|underbody wash|interior cleaning|wash packages?|detailing|full service wash|express wash packages?)\b", MatchOptions);
    private static readonly Regex Route = new(@"\b(?:directions|navigate|driving route)\b|/maps/dir/", MatchOptions);

    private static (string Hours, string Services, string Directions) Rendered(SnapshotPage? page, SnapshotEvidence evidence)
    {
        if (page is not { StatusCode: 200, GscOnly: false, RobotsAllowed: true } ||
            page.FinalUrl.Length > 0 && page.FinalUrl != page.Url)
            return ("Unknown", "Unknown", "Unknown");

        var samples = page.VisibilityRenders.Where(r => r.RequestUrl == page.Url && r.FinalUrl == page.Url
                && r.Mode == "mobile" && r.Status == 200)
            .SelectMany(r => r.VisibleFacts).ToList();
        var document = evidence.Document(page);
        var rendered = document?.BrowserUrl is { Length: > 0 } browser && browser != page.Url
            ? null : document?.Rendered;
        if (rendered != null && page.Diagnostics is { Representation: "rendered", TextSample: { } text })
            samples.Add(text);
        var sections = rendered?.Sections.Where(s => s.HeightPx > 0 && s.Passage.Length > 0).ToArray() ?? [];
        samples.AddRange(sections.Select(s => s.Passage));
        var services = sections.FirstOrDefault(s =>
            s.NormalizedHeading is "services" or "our services" or "services offered" or "amenities" &&
            !s.Passage.Equals(s.Heading, StringComparison.OrdinalIgnoreCase));
        var direction = rendered?.Anchors.FirstOrDefault(a =>
            Uri.TryCreate(a.Href, UriKind.Absolute, out var url) && url.Scheme is "https" or "http"
            && a.Href != page.Url && (Route.IsMatch(a.Text) || Route.IsMatch(url.AbsolutePath)));
        string Sample(Regex pattern) => samples.Select(sample => pattern.Match(sample)).FirstOrDefault(m => m.Success)?.Value ?? "Unknown";
        return (Sample(Schedule), services == null ? Sample(Service) : $"{services.Heading} — {services.Passage}",
            direction == null ? "Unknown" : $"{direction.Text} → {direction.Href}");
    }
}
