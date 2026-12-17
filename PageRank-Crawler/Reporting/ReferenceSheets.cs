using OfficeOpenXml;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Imports;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;
using static PageRank_Crawler.Reporting.ExcelReport;

namespace PageRank_Crawler.Reporting;

internal static class ReferenceSheets
{
    internal const int SampleLimit = 10_000;

    internal static void Write(ExcelPackage package, RunSnapshot run)
    {
        if (run.Visibility is { } visibility) WriteVisibility(package, visibility);
        if (run.OptionalImports is { } imports) WriteImports(package, imports);
        if (run.EvidenceVersion == null && run.PhaseTwoVersion == null) return;

        var fields = run.PhaseTwoVersion == null ? [] : PhaseTwoReport.Fields(run).ToList();
        Add(package, "Field Reference", Definitions(run, fields));
        if (run.PhaseTwoVersion == null) return;

        // Several source keys can use the same metric. Each example belongs to that metric once.
        var totals = fields.DistinctBy(f => f.Metric).ToDictionary(f => f.Metric, f => f.Observations);
        Add(package, "Measurement Samples", PhaseTwoReport.Samples(run).Select(s => new
        {
            s.Page, s.Subject, s.Metric, s.Value, s.Source, Units = Units(s.Metric),
            Observations = totals[s.Metric], Coverage = totals[s.Metric] > 12 ? "sampled" : "all retained values"
        }), "No matching measurements. See Field Reference for collector availability.");
    }

    private sealed record Definition(string SourceKey, string Metric, string Availability, int? Observations,
        string Units, string SnapshotEvidence, string Measurement, string Baseline, string PreviousEvidence,
        string Fixture, string Subject, string Component);

    private static IEnumerable<Definition> Definitions(RunSnapshot run, List<PhaseTwoReport.FieldRow> fields)
    {
        if (run.EvidenceVersion != null)
            foreach (var r in MappingCatalog.Rows)
                yield return new(r.SourceKey, "", "Definition only. Check snapshot path.", null,
                    r.Units, r.SnapshotEvidence, r.Measurement, r.Baseline, r.PreviousEvidence,
                    r.Fixture, r.Subject, r.Component);

        if (fields.Count == 0) yield break;
        var fixtures = PhaseTwoCatalog.Rows.ToDictionary(r => r.SourceKey, r => r.Fixture);
        const string paths = "study | pages[].study | pages[].document.raw.study | pages[].document.rendered.study";
        foreach (var f in fields)
            yield return new(f.SourceKey, f.Metric, f.Availability, f.Observations, Units(f.Metric),
                paths, f.Plan, f.Baseline, f.PriorEvidence, fixtures[f.SourceKey], "Record subject", "Study");
    }

    private static string Units(string metric) => metric switch
    {
        "geo.latitude" or "geo.longitude" => "degrees",
        "hours.startWeekSecond" or "hours.endWeekSecond" => "seconds since Monday",
        "request.wallTime" or "imageHistory.firstSeenSec" or "mediaHistory.firstSeenSec" or
            "siteHistory.latestBylineSec" or "siteHistory.latestFirstSeenSec" or "siteHistory.observedAtSec" => "Unix seconds",
        "alternate.lastModifiedMs" or "alternateHistory.firstSeenMs" or "alternateHistory.lastVerifiedMs" or
            "console.timestamp" => "Unix milliseconds",
        "pageHistory.hostAgeDays" => "days",
        "pageHistory.rawDistance" or "pageHistory.distance" or "pageHistory.lastBodyDistance" or
            "pageHistory.meanDistance" => "differing bits (64-bit SimHash)",
        "pageHistory.internalLinks" or "pageHistory.externalLinks" or "pageHistory.internalDelta" or
            "pageHistory.externalDelta" => "link occurrences",
        "date.hours" or "time.hours" => "hours",
        "date.minutes" or "time.minutes" => "minutes",
        "time.seconds" => "seconds",
        "style.opacity" => "0–1",
        "node.fontSize" or "style.fontSize" => "CSS length (unit in value)",
        "image.width" or "image.height" => "intrinsic CSS pixels",
        "asset.width" or "asset.height" or "thumbnail.width" or "thumbnail.height" or "thumbnail.originalWidth" or
            "thumbnail.originalHeight" or "preview.width" or "preview.height" => "pixels",
        "browser.exceptions" or "browser.failedRequests" or "resources.distinctUrls" or "resources.numImages" or
            "resources.numImagesWithContent" or "resources.numResources" or "resources.numResourcesWithContent" or
            "pageHistory.intervals" or "resourceHost.count" or "exception.count" => "count",
        _ when metric.EndsWith("Count", StringComparison.Ordinal) => "count",
        "money.nanos" => "billionths of currency unit",
        "money.units" => "currency units",
        "time.nanos" or "date.nanos" => "nanoseconds",
        "node.x" or "node.y" or "node.width" or "node.height" or "node.top" or "node.bottom" or
            "node.left" or "node.right" or "viewport.contentHeight" or "viewport.contentWidth" or
            "viewport.overflowPx" or "viewport.scrollX" or "viewport.scrollY" => "CSS pixels",
        _ when metric.EndsWith("E6", StringComparison.Ordinal) => "degrees × 10⁶",
        _ when metric.EndsWith("E7", StringComparison.Ordinal) => "degrees × 10⁷",
        _ when metric.EndsWith("Usec", StringComparison.Ordinal) => "Unix microseconds",
        _ when metric.EndsWith("Ms", StringComparison.Ordinal) => "milliseconds",
        _ when metric.EndsWith("Sec", StringComparison.Ordinal) || metric.EndsWith("Seconds", StringComparison.Ordinal) => "seconds",
        _ when metric.EndsWith("Fraction", StringComparison.Ordinal) || metric.StartsWith("color.", StringComparison.Ordinal) => "0–1",
        _ when metric.EndsWith("bytes", StringComparison.OrdinalIgnoreCase) || metric == "asset.bytesRead" => "bytes",
        _ => "Source value (see docs/phase-2.md)"
    };

    private static void WriteVisibility(ExcelPackage package, VisibilityReport visibility)
    {
        var rows = visibility.Findings.ToLookup(f => f.Check);
        Add(package, "Visibility", VisibilityReport.Catalog.Select(c => new
        {
            c.Id, c.Name, c.Surface, Results = rows[c.Id].Count(),
            Missing = rows[c.Id].Count(f => f.Outcome == VisibilityReport.Missing),
            Inapplicable = rows[c.Id].Count(f => f.Outcome == VisibilityReport.Inapplicable),
            Context = rows[c.Id].Count(f => f.Outcome == VisibilityReport.Context),
            Discrepancies = rows[c.Id].Count(f => f.Outcome == VisibilityReport.Discrepancy),
            Confirmed = rows[c.Id].Count(f => f.Outcome == VisibilityReport.Confirmed),
            c.Baseline, c.PriorEvidence, c.Citation, c.Limit
        }));
        Add(package, "Visibility Findings", visibility.Findings.Select(f => new
        {
            f.Check, f.Surface, f.Subject, ObservedAt = f.ObservedAt.ToString("O"),
            f.Outcome, f.Source, f.Evidence, f.Limit, f.Citation
        }), "No visibility observations were saved.");
    }

    private static void WriteImports(ExcelPackage package, ImportEvidence data)
    {
        if (data.CruxFile != null)
        {
            Add(package, "CrUX Observations", data.Crux.Take(SampleLimit), "File supplied. No matching observations.");
            if (data.Crux.Count > 0)
            {
                var sheet = package.Workbook.Worksheets["CrUX Observations"];
                sheet.Cells[2, 5, sheet.Dimension.End.Row, 6].Style.Numberformat.Format = "yyyy-mm-dd";
                sheet.Column(5).Width = sheet.Column(6).Width = 14;
            }
        }
        if (data.RdapFile != null)
            Add(package, "Registry Events", data.Registrations.Select(r => new
            {
                r.Domain, r.RegistryUrl, RetrievedAt = r.RetrievedAt.ToString("O"), r.EventAction,
                EventDate = r.EventDate?.ToString("O"), r.RegistryAgeDays, r.LastCreationDaysSince1995, r.Coverage
            }), "File supplied. No matching observations.");
        if (data.MerchantFile != null)
            Add(package, "Merchant Offers", data.Offers.Take(SampleLimit), "File supplied. No matching offers.");

        Add(package, "Data Sources", ImportReport.Fields(data).Select(f =>
        {
            var (file, count, path) = f.Input switch
            {
                "CrUX" => (data.CruxFile, data.Crux.Count, "optionalImports.crux"),
                "RDAP" => (data.RdapFile, data.Registrations.Count, "optionalImports.registrations"),
                "Owner merchant catalog" => (data.MerchantFile, data.Offers.Count, "optionalImports.offers"),
                _ => throw new InvalidDataException($"Unknown import source {f.Input}")
            };
            return new
            {
                f.SourceKey, f.Input, File = file, f.Measurement, f.Observations, f.Availability,
                SnapshotPath = path, TotalRows = count,
                Coverage = file == null ? "absent" : f.Input != "RDAP" && count > SampleLimit
                    ? "sampled (first 10,000 rows)" : "supplied", data.Version
            };
        }));
    }
}
