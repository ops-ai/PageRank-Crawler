using OfficeOpenXml;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class PageRankSheet
{
    private const string Name = "PageRank";
    private const int Header = 4;
    private static readonly (string Label, int Width)[] Columns =
    [
        ("Rank", 11), ("URL", 56), ("PageRank", 18), ("Indexable PageRank", 20),
        ("Indexable", 16), ("Inbound links", 15), ("Click depth", 14), ("GSC clicks", 15),
        ("GSC impressions", 18), ("Title", 55), ("HTTP status", 16), ("Indexability reason", 23),
        ("Indexable target", 56), ("Priority", 15), ("Evidence IDs", 112), ("Performance", 26)
    ];

    // Both graphs have a positive base score. Zero is the snapshot default for an absent score.
    internal static double? Raw(SnapshotPage? page) =>
        page is { GscOnly: false, PageRank: > 0 } ? page.PageRank : null;

    internal static double? Indexable(SnapshotPage? page) =>
        page?.HasIndexablePageRank == true ? page.IndexablePageRank : null;

    internal static void Write(ExcelPackage package, IEnumerable<SnapshotPage> pages,
        IReadOnlyList<RankedFinding> findings, int limit)
    {
        var sheets = package.Workbook.Worksheets;
        var evidence = findings.SelectMany(f => f.Finding.PageUrls.Select(url => (url, f)))
            .ToLookup(pair => pair.url, pair => pair.f, StringComparer.Ordinal);
        var ordered = pages.Where(p => !p.GscOnly).OrderByDescending(Raw).ThenBy(p => p.Url, StringComparer.Ordinal);
        var part = 0;
        var sheet = Start(package, part);
        sheets.MoveAfter(Name, Summary); // Action and evidence continuations may already exist.
        GoTo(sheets[Fix].Cells["E2"], Name, "PageRank");
        sheets[Fix].Cells["E2"].Style.Font.Bold = true;
        int row = Header, position = 0, rank = 0;
        double? previous = null;
        foreach (var page in ordered)
        {
            if (row == Header + limit)
            {
                Table(sheet, Header, row, Columns.Length, 2);
                GoTo(sheet.Cells["E1"], Part(Name, ++part), "Next sheet");
                sheet = Start(package, part);
                row = Header;
            }

            var score = Raw(page);
            position++;
            if (score != previous) rank = position;
            previous = score;
            var related = evidence[page.Url];
            object?[] values =
            [
                score.HasValue ? rank : null, page.Url, score, Indexable(page), page.Indexable ? "Yes" : "No",
                page.InboundLinks, page.ClickDepth >= 0 ? page.ClickDepth : null,
                ExcelReport.PerformanceValue(page, page.Clicks), ExcelReport.PerformanceValue(page, page.Impressions),
                page.Title, page.StatusCode > 0 ? page.StatusCode : null, page.IndexableReason, page.IndexableTarget,
                related.FirstOrDefault()?.Impact, string.Join(", ", related.Select(f => f.Finding.Id)),
                ExcelReport.PerformanceStatus(page)
            ];
            row++;
            for (var i = 0; i < values.Length; i++)
                sheet.Cells[row, i + 1].Value = values[i];
            sheet.Row(row).Height = 90;
        }

        Table(sheet, Header, row, Columns.Length, 2);
        if (position == 0)
        {
            sheet.Cells["A2"].Value = "No crawl URLs recorded. " + sheet.Cells["A2"].Text;
            sheet.Row(2).Height = 52;
        }
    }

    private static ExcelWorksheet Start(ExcelPackage package, int part)
    {
        var sheet = package.Workbook.Worksheets.Add(Part(Name, part));
        sheet.TabColor = Teal;
        sheet.Cells["A1:B1"].Merge = true;
        sheet.Cells["A1"].Value = "PageRank · Where internal link authority goes";
        Heading(sheet.Cells["A1:B1"], Teal, 15);
        sheet.Row(1).Height = 32;
        GoTo(sheet.Cells["C1"], Fix, Fix);
        GoTo(sheet.Cells["D1"], Summary, "Contents");
        GoTo(sheet.Cells["F1"], "Link Detail", "Link Detail");
        GoTo(sheet.Cells["G1"], WorkbookNavigation.Evidence, "Evidence");
        for (var i = 0; i < Columns.Length; i++)
        {
            sheet.Column(i + 1).Width = Columns[i].Width;
            sheet.Cells[Header, i + 1].Value = Columns[i].Label;
        }
        sheet.Cells["A2:E2"].Merge = true;
        sheet.Cells["A2"].Value = "PageRank measures how much authority each URL receives through internal links. Both scores come from this crawl. Google rankings and Search Console (GSC) traffic are separate.";
        sheet.Cells["A3:E3"].Merge = true;
        sheet.Cells["A3"].Value = "Indexable PageRank weights links by placement and counts only followed links between indexable pages. Ties share a rank. Blank scores or traffic mean no measurement.";
        sheet.Cells["A2:E3"].Style.WrapText = true;
        sheet.Row(2).Height = sheet.Row(3).Height = 38;
        sheet.Column(3).Style.Numberformat.Format = sheet.Column(4).Style.Numberformat.Format = "0.0000000000";
        return sheet;
    }
}
