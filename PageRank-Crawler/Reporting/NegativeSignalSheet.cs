using OfficeOpenXml;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal sealed record NegativeSignal(Finding Finding, string Label, string Severity, string Confidence,
    string DecisionTab, HistoryRow? History, string? HistoryTab)
{
    public string Trend => SignalTrend.Describe(History);
}

internal static class NegativeSignalSheet
{
    private const string Name = "Negative Signals";
    private const int Header = 4;

    // Only classified risks are included. New measurements and keyword opportunities are neutral by default.
    private static string? Label(Finding f) => f.Family switch
    {
        "error-with-inbound-links" => "Links to an error page",
        "redirect-loop" => "Redirect loop",
        "robots-blocked-but-linked" => "Linked URL blocked by robots.txt",
        "redirect-chain" => "Multiple redirects",
        "canonical-points-elsewhere" => "Different canonical destination",
        "noindex-with-inbound-links" => "Links to an excluded page",
        "rendered-only-content" => "Content depends on rendering",
        "rendered-only-links" => "Links depend on rendering",
        "missing-title" => "Missing page title",
        "missing-h1" => "Missing main heading",
        "missing-meta-description" => "Missing meta description",
        "orphan-page" => "No internal route to sitemap page",
        "duplicate-title" => f.Issues.Any(i => i.Code == "duplicate-h1") ? "Shared title and H1" : "Shared title",
        "duplicate-h1" => "Shared main heading",
        "crawl-trap" => "Excess URL variants",
        "near-duplicate" => "Very similar copy",
        "keyword-cannibalization" => $"Possible overlap in search intent\n{Preview(f.Subject, 70)}",
        "keyword-on-low-pagerank-page" => $"Weak internal support\n{Preview(f.Subject, 70)}",
        "missing-structured-data" => "Expected markup missing",
        "high-pagerank-low-impressions" => "Strong links with few impressions",
        "indexable-not-indexed" => "Indexable page absent from index",
        "google-canonical-mismatch" => "Google selected a different canonical",
        "rendered-content-loss" => "Large drop in rendered word count",
        "rendered-noindex-change" => "Noindex changes during rendering",
        "repeated-description" => "Shared meta description",
        "hreflang-return-link" => "Missing hreflang return link",
        "poor-crux" => "Poor Core Web Vital",
        "location-doorway-review" => "Possible doorway pages",
        _ when f.Family.StartsWith("visibility-", StringComparison.Ordinal) => f.Reason,
        _ => null
    };

    private static string Severity(Finding f) => f.Family switch
    {
        "error-with-inbound-links" or "redirect-loop" or "indexable-not-indexed" or
            "rendered-noindex-change" or "poor-crux" => "High",
        "missing-meta-description" or "repeated-description" or "missing-h1" or
            "duplicate-h1" or "rendered-only-links" or "keyword-cannibalization" or "keyword-on-low-pagerank-page" => "Low",
        _ when f.Evidence.Any(e => e.Outcome == Visibility.VisibilityReport.Confirmed) => "High",
        _ => "Medium"
    };

    private static string Confidence(Finding f) => f.Family switch
    {
        _ when f.List == WorkList.Fix && f.PageCount > 0 => "High",
        "poor-crux" or "rendered-noindex-change" => "High",
        "keyword-cannibalization" or "keyword-on-low-pagerank-page" or "high-pagerank-low-impressions" or
            "error-with-inbound-links" or "redirect-loop" or "location-doorway-review" => "Low",
        _ when f.Evidence.Count == 0 || f.Evidence.Any(e => e.Limit.Contains("unavailable", StringComparison.OrdinalIgnoreCase)) => "Low",
        _ when f.Evidence.All(e => e.Outcome == Visibility.VisibilityReport.Confirmed) => "High",
        _ => "Medium"
    };

    internal static IReadOnlyList<NegativeSignal> Build(IReadOnlyList<RankedFinding> ranked,
        IReadOnlyList<HistoryRow> history, int limit)
    {
        var previous = history.Select((row, i) => (row, tab: Part("Finding History", i / limit)))
            .ToDictionary(p => p.row.Id);
        var result = new List<NegativeSignal>();
        foreach (var group in ranked.GroupBy(item => item.Finding.List))
        {
            var list = group.Key == WorkList.Fix ? Fix : Review;
            var index = 0;
            foreach (var item in group)
            {
                var tab = Part(list, index++ / limit);
                var f = item.Finding;
                if (Label(f) is not { } label) continue;
                var prior = previous.GetValueOrDefault(f.Id);
                result.Add(new(f, label, Severity(f), Confidence(f), tab, prior.row, prior.tab));
            }
        }
        return result.OrderBy(s => s.Finding.List)
            .ThenBy(s => s.Severity switch { "High" => 0, "Medium" => 1, _ => 2 })
            .ThenByDescending(s => s.Finding.PageCount).ToArray();
    }

    internal static void Write(ExcelPackage package, IReadOnlyList<NegativeSignal> signals,
        IReadOnlyDictionary<string, string> destinations, int limit)
    {
        var sheets = package.Workbook.Worksheets;
        foreach (var tab in new[] { Fix, Review, WorkbookNavigation.Evidence }) GoTo(sheets[tab].Cells["F1"], Name, Name);
        var part = 0;
        var sheet = Start(package, part, signals.Count);
        sheets.MoveAfter(Name, "PageRank");
        var row = Header;
        foreach (var signal in signals)
        {
            if (row == Header + limit)
            {
                Table(sheet, Header, row, Columns.Length, 2);
                GoTo(sheet.Cells["E1"], Part(Name, ++part), "Next sheet");
                sheet = Start(package, part, signals.Count);
                row = Header;
            }
            row++;
            var f = signal.Finding;
            var example = f.Evidence.FirstOrDefault();
            object?[] values = [f.Id, signal.Label, signal.Severity, signal.Confidence, signal.Trend,
                f.PageCount, null, null, Preview(example?.Value ?? "", 155), Preview(f.Action, 180),
                signal.History?.PreviousPages, signal.History?.NetChange, null, Preview(f.Subject, 140),
                Preview(example?.SourceUrl ?? example?.PageUrl ?? "", 140), example?.Source, f.Family];
            for (var i = 0; i < values.Length; i++) sheet.Cells[row, i + 1].Value = values[i];
            Link(sheet.Cells[row, 7], signal.DecisionTab, f.Id, f.List == WorkList.Fix ? Fix : Review);
            Link(sheet.Cells[row, 8], destinations[f.Id], f.Id, "View evidence");
            if (signal.HistoryTab != null) Link(sheet.Cells[row, 13], signal.HistoryTab, f.Id, "Compare");
            sheet.Cells[row, 3].Style.Font.Bold = true;
            sheet.Cells[row, 3].Style.Font.Color.SetColor(signal.Severity == "High" ? Amber : Navy);
            sheet.Row(row).Height = 96;
        }
        Table(sheet, Header, row, Columns.Length, 2);
    }

    private static string Preview(string value, int max) => value.Length <= max ? value :
        value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)] + "…";

    private static readonly (string Label, int Width)[] Columns =
    [
        ("ID", 23), ("Risk", 35), ("Severity", 15), ("Confidence", 17), ("Reach trend", 19),
        ("Pages", 13), ("Decision", 20), ("Evidence", 20), ("Example observation", 46),
        ("Next step", 51), ("Prior pages", 16), ("Net change", 16), ("History", 16),
        ("Subject", 43), ("Example page", 44), ("Evidence source", 36), ("Check", 33)
    ];

    private static ExcelWorksheet Start(ExcelPackage package, int part, int count)
    {
        var sheet = package.Workbook.Worksheets.Add(Part(Name, part));
        sheet.TabColor = Amber;
        sheet.Cells["A1:B1"].Merge = true;
        sheet.Cells["A1"].Value = sheet.Name;
        Heading(sheet.Cells["A1:B1"], Amber, 15);
        sheet.Row(1).Height = 32;
        GoTo(sheet.Cells["C1"], Fix, Fix);
        GoTo(sheet.Cells["D1"], Summary, "Contents");
        GoTo(sheet.Cells["G1"], "Finding History", "All history");
        GoTo(sheet.Cells["H1"], Review, Review);
        sheet.Cells["A2:J2"].Merge = true;
        sheet.Cells["A2"].Value = (count == 0 ? "No current signals. Check coverage. " : $"{count} current risks. ") +
            "Severity estimates potential harm. Confidence describes the evidence. Only Fix First contains confirmed repairs. These checks cannot establish a Google penalty.";
        sheet.Cells["A3:J3"].Merge = true;
        sheet.Cells["A3"].Value = "Trend compares affected pages. Partial or unknown means incomplete evidence. See All history for resolved and unverified groups.";
        sheet.Cells["A2:J3"].Style.WrapText = true;
        sheet.Row(2).Height = sheet.Row(3).Height = 30;
        for (var i = 0; i < Columns.Length; i++)
        {
            sheet.Column(i + 1).Width = Columns[i].Width;
            sheet.Cells[Header, i + 1].Value = Columns[i].Label;
        }
        return sheet;
    }
}
