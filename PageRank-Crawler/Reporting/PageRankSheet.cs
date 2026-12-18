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
        ("Rank", 11), ("URL", 56), ("Relative score (0–100)", 19), ("Authority share", 17),
        ("Indexable rank", 16), ("Indexable score (0–100)", 20), ("Indexable share", 18),
        ("PageRank (raw)", 21), ("Raw source", 19), ("Indexable PageRank (raw)", 24), ("Indexable source", 19),
        ("Indexable", 16), ("Inbound links", 15), ("Click depth", 14), ("GSC clicks", 15),
        ("GSC impressions", 18), ("Title", 55), ("HTTP status", 16), ("Indexability reason", 23),
        ("Indexable target", 56), ("Priority", 15), ("Evidence IDs", 112), ("Performance", 26)
    ];

    internal static double? Raw(SnapshotPage? page) => PageRankDisplay.RawValue(page);
    internal static double? Indexable(SnapshotPage? page) => PageRankDisplay.IndexableValue(page);

    internal static void Write(ExcelPackage package, IEnumerable<SnapshotPage> pages,
        IReadOnlyList<RankedFinding> findings, int limit)
    {
        var sheets = package.Workbook.Worksheets;
        var evidence = findings.SelectMany(f => f.Finding.PageUrls.Select(url => (url, f)))
            .ToLookup(pair => pair.url, pair => pair.f, StringComparer.Ordinal);
        var display = new PageRankDisplay(pages);
        var part = 0;
        var sheet = Start(package, part);
        sheets.MoveAfter(Name, Summary); // Action and evidence continuations may already exist.
        GoTo(sheets[Fix].Cells["E2"], Name, "PageRank");
        sheets[Fix].Cells["E2"].Style.Font.Bold = true;
        int row = Header;
        foreach (var page in display.OrderedPages)
        {
            if (row == Header + limit)
            {
                Table(sheet, Header, row, Columns.Length, 2);
                GoTo(sheet.Cells["E1"], Part(Name, ++part), "Next sheet");
                sheet = Start(package, part);
                row = Header;
            }

            var raw = display.Raw(page);
            var indexable = display.Indexable(page);
            var related = evidence[page.Url];
            object?[] values =
            [
                raw?.Rank, page.Url, raw?.Score, raw?.Share, indexable?.Rank, indexable?.Score, indexable?.Share,
                raw?.Original, raw?.Source, indexable?.Original, indexable?.Source, page.Indexable ? "Yes" : "No",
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
        if (display.OrderedPages.Count == 0)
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
        sheet.Cells["A2:G2"].Merge = true;
        sheet.Cells["A2"].Value = "Score = 100 × raw value / graph maximum. Share = raw value / graph total. Each graph spans all tabs for this crawl. Ties share a rank. Google rankings are separate.";
        sheet.Cells["A3:G3"].Merge = true;
        sheet.Cells["A3"].Value = "PageRank covers all scored crawl URLs. Indexable PageRank covers scored indexable URLs and weights followed links by placement. Blanks mean unmeasured. Search Console-only URLs are excluded.";
        sheet.Cells["A2:G3"].Style.WrapText = true;
        sheet.Row(2).Height = sheet.Row(3).Height = 38;
        sheet.Column(3).Style.Numberformat.Format = sheet.Column(6).Style.Numberformat.Format = "0.00";
        sheet.Column(4).Style.Numberformat.Format = sheet.Column(7).Style.Numberformat.Format = "0.0000%";
        sheet.Column(8).Style.Numberformat.Format = sheet.Column(10).Style.Numberformat.Format = "0.0000000000";
        return sheet;
    }
}
