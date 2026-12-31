using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Visibility.VisibilityReport;

namespace PageRank_Crawler.Visibility;

internal static class VisibilityAnalysis
{
    internal static void Apply(RunSnapshot run, VisibilityInputs plan, string? runDirectory = null)
    {
        var report = new VisibilityReport { StoreUrls = plan.Stores.Select(s => s.Url).ToList() };
        var pages = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        StoreChecks.Apply(report, plan, run, pages, runDirectory);
        ContentChecks.Apply(report, plan, run, pages, runDirectory);
        Search(report, run, plan.Search, plan.Results, plan.ObservedAt ?? run.CrawledAt);
        foreach (var id in new[] { 15, 16 })
            report.Add(
                id,
                run.Host,
                run.CrawledAt,
                Context,
                "dated Google announcement",
                Catalog[id - 1].Limit
            );
        foreach (var check in Catalog.Where(c => !report.Findings.Any(f => f.Check == c.Id)))
        {
            report.Add(
                check.Id,
                run.Host,
                run.CrawledAt,
                Missing,
                "crawl coverage",
                check.Id switch
                {
                    7 =>
                        "No confirmed active account suspension joined to a management account and its profiles.",
                    8 =>
                        "Need adjacent, equal-length GSC query/page/device/country periods for a directory.",
                    10 =>
                        "Need observed query/page pairs for roster location URLs or a dated result observation.",
                    12 => "No configured finder/locale comparison with matched store targets.",
                    14 => "No intended watch page or observed incidental video.",
                    17 => "No approved alias-to-destination comparison.",
                    18 => "No successful mobile viewport capture.",
                    _ => "Applicable owner roster, observation or declared audit goal unavailable.",
                }
            );
        }
        run.Visibility = report;
    }

    internal static void ApplyGsc(RunSnapshot run, GscImport input)
    {
        if (run.Visibility is not { } report)
            return;
        report.Findings.RemoveAll(f =>
            f.Check is 8 or 10 && f.Source.StartsWith("GSC import: ", StringComparison.Ordinal)
        );
        var additional = new VisibilityReport { StoreUrls = report.StoreUrls };
        Search(additional, run, input.VisibilitySlices, [], DateTimeOffset.UtcNow);
        if (!additional.Findings.Any(f => f.Check == 10))
        {
            var stores = report.StoreUrls.ToHashSet(StringComparer.Ordinal);
            foreach (
                var group in input
                    .Queries.Where(q => stores.Contains(q.Page) && q.Impressions > 0)
                    .GroupBy(q => q.Query)
            )
            {
                var urls = group.Select(q => q.Page).Distinct().Order().ToArray();
                if (urls.Length > 1)
                    additional.Add(
                        10,
                        group.Key,
                        DateTimeOffset.UtcNow,
                        Context,
                        input.Source,
                        $"Paired GSC rows, {input.StartDate} to {input.EndDate}; all devices and countries; location URLs [{string.Join(", ", urls)}]; rankings and simultaneous appearances unknown."
                    );
            }
        }
        foreach (var id in new[] { 8, 10 })
        {
            if (additional.Findings.Any(f => f.Check == id))
                report.Findings.RemoveAll(f =>
                    f.Check == id && f.Outcome == Missing && f.Source == "crawl coverage"
                );
            else
                additional.Add(
                    id,
                    run.Host,
                    DateTimeOffset.UtcNow,
                    Missing,
                    input.Source,
                    "No comparable scoped rows for this check in the import."
                );
        }
        report.Findings.AddRange(
            additional.Findings.Select(f => f with { Source = "GSC import: " + f.Source })
        );
    }

    private static void Search(
        VisibilityReport report,
        RunSnapshot run,
        IEnumerable<SearchSlice> input,
        IEnumerable<SerpInput> results,
        DateTimeOffset at
    )
    {
        var urls = run.Pages.Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var rows = input
            .Where(r =>
                urls.Contains(r.Page)
                && r.End >= r.Start
                && r.Start != default
                && !string.IsNullOrWhiteSpace(r.Query)
                && !string.IsNullOrWhiteSpace(r.Device)
                && !string.IsNullOrWhiteSpace(r.Country)
                && !string.IsNullOrWhiteSpace(r.Source)
                && double.IsFinite(r.Impressions)
                && r.Impressions >= 0
                && double.IsFinite(r.Clicks)
                && r.Clicks >= 0
            )
            .Distinct()
            .GroupBy(r => (r.Page, r.Query, r.Device, r.Country, r.Start, r.End, r.Source))
            .Where(g => g.Count() == 1)
            .Select(g => g.Single())
            .ToList();
        foreach (
            var g in rows.GroupBy(r =>
                (Directory: DirectoryOf(r.Page), r.Query, r.Device, r.Country, r.Source)
            )
        )
        {
            var periods = g.GroupBy(r => (r.Start, r.End))
                .ToDictionary(p => p.Key, p => p.ToArray());
            foreach (var (current, b) in periods)
            {
                int length = current.End.DayNumber - current.Start.DayNumber + 1;
                if (
                    current.Start.DayNumber < length
                    || !periods.TryGetValue(
                        (current.Start.AddDays(-length), current.Start.AddDays(-1)),
                        out var a
                    )
                )
                    continue;
                var common = a.Select(r => r.Page).Intersect(b.Select(r => r.Page)).ToHashSet();
                if (common.Count == 0)
                    continue;
                var before = a.Where(r => common.Contains(r.Page)).ToArray();
                var after = b.Where(r => common.Contains(r.Page)).ToArray();
                report.Add(
                    8,
                    g.Key.Directory,
                    at,
                    Context,
                    g.Key.Source,
                    $"Query [{g.Key.Query}], device {g.Key.Device}, country {g.Key.Country}, {common.Count} paired pages; {before[0].Start}–{before[0].End}: {before.Sum(r => r.Clicks)} clicks / {before.Sum(r => r.Impressions)} impressions; {current.Start}–{current.End}: {after.Sum(r => r.Clicks)} / {after.Sum(r => r.Impressions)}. Investigate observed changes within sampled coverage."
                );
            }
        }
        var storeUrls = report.StoreUrls.ToHashSet(StringComparer.Ordinal);
        foreach (
            var g in rows.Where(r => storeUrls.Contains(r.Page) && r.Impressions > 0)
                .GroupBy(r => (r.Query, r.Device, r.Country, r.Start, r.End, r.Source))
        )
        {
            var locations = g.Select(r => r.Page).Distinct().Order().ToArray();
            if (locations.Length > 1)
                report.Add(
                    10,
                    g.Key.Query,
                    at,
                    Context,
                    g.Key.Source,
                    $"{g.Key.Start}–{g.Key.End}, {g.Key.Device}, {g.Key.Country}; location pages with impressions [{string.Join(", ", locations)}]. Result positions and simultaneous appearances unknown; shared queries alone do not support a Phase 3 doorway finding."
                );
        }
        foreach (
            var r in results.Where(r =>
                r.At != default
                && !string.IsNullOrWhiteSpace(r.Source)
                && !string.IsNullOrWhiteSpace(r.Query)
            )
        )
        {
            var observed = r.Pages.Where(storeUrls.Contains).Distinct().ToList();
            if (observed.Count > 0)
                report.Add(
                    10,
                    r.Query,
                    r.At,
                    Context,
                    r.Source,
                    $"Dated results observation, {r.Device}, {r.Country}; roster listings actually observed [{string.Join(", ", observed)}]."
                );
        }
    }

    private static string DirectoryOf(string url)
    {
        var u = new Uri(url);
        var path = u.AbsolutePath.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return u.GetLeftPart(UriPartial.Authority) + (slash < 0 ? "/" : path[..(slash + 1)]);
    }
}
