using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class PageRankWorkbookTests
{
    [Fact]
    public void Ranked_pages_continue_across_sheets_without_ranking_search_only_or_unknown_scores()
    {
        var run = Login(); // Multiple evidence sheets even at a two-row limit.
        run.GscImported = true;
        run.Pages[1].PageRank = run.Pages[0].PageRank = .32;
        run.Pages[1].IndexablePageRank = .00000032;
        run.Pages[1].HasSearchPerformanceRow = true;
        run.Pages[1].InboundLinks = 9;
        run.Pages[1].ClickDepth = 0;
        run.Pages[2].PageRank = .13;
        run.Pages[2].Indexable = false;
        run.Pages.Add(new() { Url = Site + "/search", GscOnly = true, HasSearchPerformanceRow = true, Clicks = 12 });
        using var book = Export(run, 2);
        var sheets = book.Workbook.Worksheets;
        Assert.Equal(new[] { "Fix First", "Needs Review", "Affected Pages", "Crawl Summary", "PageRank" },
            sheets.Take(5).Select(s => s.Name));
        foreach (var source in new[] { "Fix First", "Crawl Summary" })
            Assert.Contains(sheets[source].Cells, c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'PageRank'!A1" });

        var first = sheets["PageRank"];
        Assert.True(first.Tables[0].ShowFilter);
        Assert.Equal(4d, first.View.PaneSettings.YSplit);
        Assert.Equal(2d, first.View.PaneSettings.XSplit);
        Assert.Contains("Google", first.Cells["A2"].Text);
        Assert.Contains("Indexable PageRank", first.Cells["A3"].Text);
        Assert.Contains(first.Cells, c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'PageRank 2'!A1" });
        Assert.Equal("1", first.Cells["A5"].Text);
        Assert.Equal("1", first.Cells["A6"].Text);
        Assert.Equal(Site + "/Login", first.Cells["B5"].Text);
        Assert.Equal(Site + "/login", first.Cells["B6"].Text);
        Assert.Equal(.32, first.Cells["C5"].Value);
        Assert.Equal(.00000032, first.Cells["D5"].Value);
        Assert.Contains("32", first.Cells["D5"].Text);
        Assert.Equal("9", Value(first, 5, "Inbound links").Text);
        Assert.Equal("0", Value(first, 5, "Click depth").Text);
        Assert.Null(Value(first, 6, "Click depth").Value);
        foreach (var column in new[] { "GSC clicks", "GSC impressions" })
        {
            Assert.Equal(0d, Value(first, 5, column).Value);
            Assert.Null(Value(first, 6, column).Value);
        }
        Assert.Contains(sheets["Needs Review"].Cells["F5"].Text, Value(first, 5, "Evidence IDs").Text);
        Assert.Equal("3", sheets["PageRank 2"].Cells["A5"].Text);
        Assert.Null(sheets["PageRank 2"].Cells["D5"].Value);
        Assert.Null(sheets["PageRank 2"].Cells["A6"].Value);
        Assert.Null(sheets["PageRank 2"].Cells["C6"].Value);
        Assert.Null(sheets["PageRank 4"]);
        Assert.Null(Value(sheets["GSC Pages"], 3, "IndexablePageRank").Value);
        foreach (var column in new[] { "PageRank", "IndexablePageRank" })
            Assert.Null(Value(sheets["Page Stats 4"], 2, column).Value);
    }

    [Fact]
    public void Targeting_preserves_best_match_and_restores_missing_terms_without_inventing_metrics()
    {
        var run = Run();
        run.Pages = [new() { Url = Site }, new() { Url = Site + "/a", Indexable = true, IndexablePageRank = .05 }];
        run.KeywordHits = [
            new() { Keyword = "wash", Url = Site, TitleHits = 1, Score = 10 },
            new() { Keyword = "wash", Url = Site + "/a", UrlHits = 1, Score = 6 },
            new() { Keyword = "wax", Url = Site + "/a", BodyCount = 3, Score = 3 }
        ];
        foreach (var term in new[] { "wax", "no match", "no match" })
            run.Issues.Add(new() { Code = "keyword-without-page", Detail = $"No indexable title, H1, or URL targets \"{term}\"" });
        using var book = Export(run);
        var sheet = book.Workbook.Worksheets["Keyword Targeting"];
        Assert.Equal(4, sheet.Dimension.End.Row);
        Assert.Equal(Site, Value(sheet, 2, "BestUrl").Text);
        Assert.Equal("1", Value(sheet, 2, "TitleHits").Text);
        Assert.Equal("Target found", Value(sheet, 2, "Status").Text);
        Assert.Equal(Site + "/a", Value(sheet, 2, "BestIndexableTarget").Text);
        Assert.Equal(.05, Value(sheet, 2, "IndexablePageRank").Value);
        Assert.Equal("No indexable target", Value(sheet, 3, "Status").Text);
        Assert.Equal("3", Value(sheet, 3, "BodyCount").Text);
        Assert.Equal("no match", Value(sheet, 4, "Keyword").Text);
        Assert.Equal("No matches recorded", Value(sheet, 4, "Status").Text);
        Assert.Null(Value(sheet, 4, "Score").Value);
        foreach (var row in new[] { 3, 4 })
        {
            Assert.Empty(Value(sheet, row, "BestIndexableTarget").Text);
            Assert.Null(Value(sheet, row, "IndexablePageRank").Value);
        }
    }

    private static ExcelRange Value(ExcelWorksheet sheet, int row, string column) =>
        sheet.Cells[row, sheet.Tables[0].Columns[column].Position + 1];

    private static ExcelPackage Export(RunSnapshot run, int limit = 100)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.WriteCopies(run, [path], dataRowsPerSheet: limit);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally { folder.Delete(true); }
    }
}
