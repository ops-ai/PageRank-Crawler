using PageRank_Crawler.Models;
using static PageRank_Crawler.Visibility.VisibilityReport;

namespace PageRank_Crawler.Visibility;

internal static class ContentChecks
{
    internal static void Apply(
        VisibilityReport report,
        VisibilityInputs plan,
        RunSnapshot run,
        Dictionary<string, SnapshotPage> pages,
        string? runDirectory = null
    )
    {
        var renders = run.Pages.SelectMany(p => p.VisibilityRenders).ToLookup(r => r.RequestUrl);
        foreach (var s in plan.Stores)
        {
            var mobile = renders[s.Url]
                .FirstOrDefault(r => r.Mode == "mobile" && r.FinalUrl == s.Url);
            var desktop = renders[s.Url]
                .FirstOrDefault(r => r.Mode == "desktop" && r.FinalUrl == s.Url);
            void Add(int id, string outcome, string evidence) =>
                report.Add(
                    id,
                    s.Url,
                    mobile?.At ?? run.CrawledAt,
                    outcome,
                    $"{plan.Source} @ {plan.ObservedAt:O}; rendered DOM",
                    evidence
                );
            var facts = new[] { s.Address, s.HoursText }
                .OfType<string>()
                .Concat(s.Services)
                .Distinct()
                .ToList();
            if (mobile == null || desktop == null || facts.Count == 0)
                Add(
                    11,
                    Missing,
                    "Expected store facts and successful mobile and desktop renders of the same URL required."
                );
            else
            {
                var absent = facts
                    .Where(f => desktop.DomFacts.Contains(f) && !mobile.DomFacts.Contains(f))
                    .ToArray();
                var unseen = facts
                    .Where(f => !desktop.DomFacts.Contains(f) && !mobile.DomFacts.Contains(f))
                    .ToArray();
                Add(
                    11,
                    absent.Length > 0 && mobile.DomComplete ? Discrepancy
                        : unseen.Length > 0 || !mobile.DomComplete || !desktop.DomComplete ? Missing
                        : Context,
                    $"Mobile {mobile.Status} {mobile.Width}x{mobile.Height} @ {mobile.At:O}; desktop {desktop.Status} {desktop.Width}x{desktop.Height} @ {desktop.At:O}; desktop-only [{string.Join("; ", absent)}]; present in mobile DOM [{string.Join("; ", facts.Intersect(mobile.DomFacts))}]; unobserved on both [{string.Join("; ", unseen)}]. No interaction."
                );
            }
            if (s.Campaigns.Count == 0)
                Add(
                    9,
                    Inapplicable,
                    "No freshness-sensitive promotion or holiday-hours fact designated for this store."
                );
            foreach (var c in s.Campaigns)
            {
                if (mobile == null || s.TimeZone == null)
                {
                    Add(9, Missing, "Successful mobile render and store time zone required.");
                    continue;
                }
                var day = DateOnly.FromDateTime(
                    TimeZoneInfo
                        .ConvertTime(mobile.At, TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone))
                        .DateTime
                );
                bool present = mobile.VisibleFacts.Contains(c.Literal);
                Add(
                    9,
                    c.ValidThrough < day && present ? Discrepancy
                        : !present && !mobile.VisibleComplete ? Missing
                        : Context,
                    $"{c.Kind}; approved through {c.ValidThrough:yyyy-MM-dd}; observed local date {day:yyyy-MM-dd}; visible literal [{c.Literal}] observed={present}."
                );
            }
            var storePage = pages.GetValueOrDefault(s.Url);
            var attachedStore = false;
            if (storePage != null && storePage.Document == null && !string.IsNullOrWhiteSpace(runDirectory))
            {
                var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(runDirectory, storePage.Url);
                if (evidence != null)
                {
                    storePage.Document = evidence.Document;
                    attachedStore = true;
                }
            }
            ReviewStars(report, s, storePage, run, plan);
            if (attachedStore && storePage != null)
                storePage.Document = null;
        }
        var outgoing = run
            .Links.Where(l =>
                !l.External
                && !l.Nofollow
                && pages.TryGetValue(l.From, out var p)
                && p.StatusCode is >= 200 and < 300
            )
            .ToLookup(l => l.From, l => l.To);
        foreach (var f in plan.Finders)
        {
            var reachable = new HashSet<string> { f.Url };
            var pending = new Queue<string>();
            pending.Enqueue(f.Url);
            while (pending.TryDequeue(out var u))
                foreach (var target in outgoing[u])
                    if (reachable.Add(target))
                        pending.Enqueue(target);
            var baseline = renders[f.Url].FirstOrDefault(r => r.Mode == "mobile");
            foreach (var variant in f.Variants)
            {
                var url = plan.Stores.First(s => s.StoreId == variant.StoreId).Url;
                var other = renders[f.Url]
                    .FirstOrDefault(r => r.Mode == "locale:" + variant.Language);
                bool adequate =
                    baseline?.GeoPermission == "denied"
                    && other?.GeoPermission == "denied"
                    && baseline.LinksComplete
                    && other.LinksComplete
                    && other
                        .AcceptLanguage?.Split(',')[0]
                        .Trim()
                        .Equals(variant.Language, StringComparison.OrdinalIgnoreCase) == true;
                bool gap =
                    adequate
                    && !baseline!.LinkedTargets.Contains(url)
                    && other!.LinkedTargets.Contains(url)
                    && !reachable.Contains(url);
                report.Add(
                    12,
                    f.Url,
                    other?.At ?? run.CrawledAt,
                    !adequate ? Missing
                        : gap ? Discrepancy
                        : Context,
                    "fresh browser contexts; no geolocation grant; sampled crawl graph",
                    $"Store {variant.StoreId} ({url}); GET {f.Url}; default [{baseline?.AcceptLanguage ?? "header unreported"}] => {baseline?.FinalUrl} @ {baseline?.At:O}, permission {baseline?.GeoPermission}, linked={baseline?.LinkedTargets.Contains(url)}; "
                        + $"requested {variant.Language}, observed [{other?.AcceptLanguage}] => {other?.FinalUrl}, permission {other?.GeoPermission}, linked={other?.LinkedTargets.Contains(url)}; observed default crawl path={reachable.Contains(url)}."
                );
            }
        }
        foreach (var w in plan.WatchPages)
        {
            var r = renders[w.Url].FirstOrDefault(r => r.Mode == "mobile" && r.FinalUrl == w.Url);
            var confirmed =
                !string.IsNullOrWhiteSpace(w.Decision)
                && !string.IsNullOrWhiteSpace(w.DecisionSource)
                && w.DecisionAt != null;
            report.Add(
                14,
                w.Url,
                r?.At ?? run.CrawledAt,
                r == null ? Missing
                    : !r.PlayerFound || !r.PlayerVisible || r.PlayerState == "media error"
                        ? Discrepancy
                    : Context,
                "owner watch-page goal; mobile render",
                $"Intended primary player {w.PlayerUrl}; present={r?.PlayerFound}; visible={r?.PlayerVisible}; top={r?.PlayerTop} CSS px, size={r?.PlayerWidth}x{r?.PlayerHeight}, viewport={r?.Width}x{r?.Height}; {r?.PlayerState}."
            );
            if (confirmed)
                report.Add(
                    14,
                    w.Url,
                    w.DecisionAt!.Value,
                    Confirmed,
                    w.DecisionSource!,
                    w.Decision!
                );
        }
        var watchUrls = plan.WatchPages.Select(w => w.Url).ToHashSet(StringComparer.Ordinal);
        foreach (var page in run.Pages)
        {
            if (watchUrls.Contains(page.Url))
                continue;
            var attached = false;
            if (page.Document == null && !string.IsNullOrWhiteSpace(runDirectory))
            {
                var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(runDirectory, page.Url);
                if (evidence != null)
                {
                    page.Document = evidence.Document;
                    attached = true;
                }
            }
            if (page.Document?.Rendered is { } rendered)
            {
                var observed = rendered
                    .Embedded.Where(e => e.Name == "iframe")
                    .Select(e => EmbeddedVideo(e.Value))
                    .OfType<string>()
                    .Distinct()
                    .ToList();
                if (
                    rendered.Study.Any(e =>
                        e.Kind == "media" && e.Values.GetValueOrDefault("kind") == "video"
                    )
                )
                    observed.Add("HTML video element");
                if (observed.Count > 0)
                    report.Add(
                        14,
                        page.Url,
                        run.CrawledAt,
                        Inapplicable,
                        "rendered page",
                        $"{string.Join(", ", observed)} observed; owner has not designated a watch-page goal."
                    );
            }
            if (attached)
                page.Document = null;
        }
        foreach (var a in plan.Aliases)
        {
            var r = renders[a.Url].FirstOrDefault(r => r.Mode == "mobile");
            report.Add(
                17,
                a.Url,
                r?.At ?? run.CrawledAt,
                r == null ? Missing
                    : r.FinalUrl != a.ExpectedUrl && r.ParkingMarker != null ? Discrepancy
                    : Context,
                "approved brand destination; browser navigation",
                $"Expected {a.ExpectedUrl}; observed {r?.FinalUrl} (HTTP {r?.Status}); parking text [{r?.ParkingMarker}]."
            );
        }
        foreach (
            var r in run
                .Pages.SelectMany(p => p.VisibilityRenders)
                .Where(r => r.Mode == "mobile" && r.Ads.Count > 0)
                .DistinctBy(r =>
                    (r.FinalUrl, r.Width, r.Height, string.Join(",", r.Ads), r.ContentTop)
                )
        )
        {
            var overlayPage = pages.GetValueOrDefault(r.FinalUrl);
            var attachedOverlay = false;
            if (overlayPage != null && overlayPage.Document == null && !string.IsNullOrWhiteSpace(runDirectory))
            {
                var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(runDirectory, overlayPage.Url);
                if (evidence != null)
                {
                    overlayPage.Document = evidence.Document;
                    attachedOverlay = true;
                }
            }
            var overlay = overlayPage
                ?.Document?.Rendered?.Study.FirstOrDefault(e => e.Kind == "viewport")
                ?.Values.GetValueOrDefault("maxOverlayFraction");
            if (attachedOverlay && overlayPage != null)
                overlayPage.Document = null;
            var overlayReference =
                r.Ads.Any(ad => ad.Position is "fixed" or "sticky")
                && double.TryParse(
                    overlay,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var overlap
                )
                && overlap > 0
                    ? $" Related viewport observation for {r.FinalUrl}: maxOverlayFraction={overlay} (all overlays)."
                    : "";
            var positions = string.Join(
                "; ",
                r.Ads.Select(a =>
                    $"{a.Tag} {a.Position} at ({a.X:0},{a.Y:0}) {a.Width:0}x{a.Height:0}"
                )
            );
            report.Add(
                18,
                r.FinalUrl,
                r.At,
                Context,
                "fixed mobile viewport; rendered ad regions",
                $"Viewport {r.Width}x{r.Height} CSS px; identified first-screen ads [{positions}]; first substantive content top={r.ContentTop} CSS px; layout sample complete={r.LayoutComplete}; screenshot={r.Screenshot ?? "unavailable"}.{overlayReference}"
            );
        }
        if (!report.Findings.Any(f => f.Check == 18) && renders.Any())
        {
            var observed = renders.SelectMany(g => g).Where(r => r.Mode == "mobile").ToArray();
            if (observed.Length > 0)
                report.Add(
                    18,
                    run.Host,
                    run.CrawledAt,
                    observed.Any(r => !r.LayoutComplete) ? Missing : Context,
                    "mobile viewport samples",
                    $"No identifiable first-screen ad region observed in {observed.Length} render samples."
                );
        }
    }

    private static string? EmbeddedVideo(string src)
    {
        if (
            !Uri.TryCreate(src, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0
            || !uri.IsDefaultPort
        )
            return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        if (
            uri.IdnHost == "player.vimeo.com"
            && System.Text.RegularExpressions.Regex.IsMatch(path, @"^/video/[0-9]+$")
        )
            return System.Web.HttpUtility.ParseQueryString(uri.Query)["background"] is "1" or "true"
                ? "Vimeo background video iframe"
                : "Vimeo video iframe";
        if (
            uri.IdnHost
                is "www.youtube.com"
                    or "youtube.com"
                    or "www.youtube-nocookie.com"
                    or "youtube-nocookie.com"
            && System.Text.RegularExpressions.Regex.IsMatch(path, @"^/embed/[A-Za-z0-9_-]{11}$")
        )
            return "YouTube video iframe";
        return null;
    }

    private static void ReviewStars(
        VisibilityReport report,
        StoreInput store,
        SnapshotPage? page,
        RunSnapshot run,
        VisibilityInputs plan
    )
    {
        var rows = page
            ?.Document?.Rendered?.Study?.Where(r => r.Kind.StartsWith("schema."))
            .ToList();
        var representation = "rendered schema graph";
        if (rows?.Count is null or 0)
        {
            rows = page
                ?.Document?.Raw?.Study.Where(r => r.Source is "raw microdata" or "raw RDFa")
                .ToList();
            representation = "publisher microdata/RDFa in the HTTP response";
        }
        var owners = StoreChecks.OwnedEntities(store, rows);
        bool Related(string value, string owner) =>
            value == owner
            || Uri.TryCreate(new Uri(store.Url), value, out var u) && u.AbsoluteUri == owner;
        var hits = rows
            ?.Where(r => r.Kind is "schema.Review" or "schema.AggregateRating")
            .Where(r =>
            {
                if (r.Values.GetValueOrDefault("itemReviewed") is { } id)
                    return owners.Any(o => Related(id, o.Subject));
                var reviewed = rows.Where(e =>
                        e.Values.GetValueOrDefault("parent") == r.Subject
                        && e.Values.GetValueOrDefault("relation") == "itemReviewed"
                    )
                    .ToList();
                if (reviewed.Count > 0)
                    return reviewed.Any(e => owners.Any(o => o.Subject == e.Subject));
                return owners.Any(o =>
                    r.Values.GetValueOrDefault("parent") == o.Subject
                    && r.Values.GetValueOrDefault("relation") is "review" or "aggregateRating"
                );
            })
            .ToArray();
        var outcome =
            store.ExpectsStars == false ? Inapplicable
            : store.ExpectsStars == null
            || store.ControlsReviews == null
            || rows == null
            || owners.Count == 0
                ? Missing
            : hits?.Length > 0 && store.ControlsReviews == true ? Discrepancy
            : Context;
        report.Add(
            13,
            store.Url,
            page?.Http?.StartedAt ?? run.CrawledAt,
            outcome,
            plan.Source + "; " + representation,
            $"Expected organic stars={store.ExpectsStars}; controls reviews={store.ControlsReviews}; owned entities [{string.Join(", ", owners.Select(o => o.Subject))}]; associated review markup [{string.Join(", ", hits?.Select(r => r.Subject) ?? [])}]."
        );
    }
}
