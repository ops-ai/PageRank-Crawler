using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class NegativeSignalTests
{
    [Fact]
    public void Signals_share_decision_ids_and_link_to_split_evidence_and_history()
    {
        var run = Login();
        run.Pages.Add(new() { Url = Site + "/dead", StatusCode = 404 });
        run.Links.Add(new() { From = Site + "/login", To = Site + "/dead", Count = 3 });
        run.Issues.Add(new() { Code = "error-with-inbound-links", Url = Site + "/dead" });
        run.Issues.Add(new() { Code = "keyword-without-page", Detail = "unused" });
        var history = FindingHistory.Compare(run, []);
        using var book = Export(run, history, 1);
        var sheets = book.Workbook.Worksheets;
        var fix = sheets["Negative Signals"];
        var review = sheets["Negative Signals 2"];
        Assert.Null(sheets["Negative Signals 3"]);
        Assert.Equal(sheets["Fix First"].Cells["F5"].Text, fix.Cells["A5"].Text);
        Assert.Equal("High", fix.Cells["C5"].Text);
        Assert.Equal("High", fix.Cells["D5"].Text);
        Assert.Equal("Baseline", fix.Cells["E5"].Text);
        Assert.Equal("1", fix.Cells["F5"].Text);
        Assert.Contains("Fix First", fix.Cells["G5"].Formula);
        Assert.Contains("404", fix.Cells["I5"].Text);
        Assert.Equal("6", review.Cells["F5"].Text);
        Assert.Contains("Needs Review", review.Cells["G5"].Formula);
        Assert.Contains("Affected Pages 2", review.Cells["H5"].Formula);
        var part = Array.FindIndex(history.ToArray(), h => h.Id == review.Cells["A5"].Text);
        Assert.True(part >= 0);
        Assert.Contains(WorkbookNavigation.Part("Finding History", part) + "'", review.Cells["M5"].Formula);
        Assert.Equal("High", sheets["Affected Pages"].Cells["U5"].Text);
    }

    [Fact]
    public void Weak_keyword_match_is_named_and_prioritized_below_direct_observations()
    {
        var run = Login();
        var page = run.Pages[0];
        page.IndexablePageRank = 1;
        run.Issues.Add(new() { Code = "keyword-on-low-pagerank-page", Url = page.Url, Detail = "\"gym in Columbus\" is targeted here" });
        var ranked = FindingPriority.Rank(run, FindingBuilder.Build(run));
        var signals = NegativeSignalSheet.Build(ranked, [], 100);
        Assert.Equal("duplicate-title", signals[0].Finding.Family);
        Assert.Equal("Low", signals[1].Severity);
        Assert.Equal("Low", signals[1].Confidence);
        Assert.Contains("gym in Columbus", signals[1].Label);
    }

    [Fact]
    public void No_current_risks_means_no_active_repairs_from_history()
    {
        var run = Run();
        var old = Login();
        old.CrawledAt = run.CrawledAt.AddDays(-1);
        using var book = Export(run, FindingHistory.Compare(run, [old]), 10);
        var signals = book.Workbook.Worksheets["Negative Signals"];
        Assert.Contains("No current", signals.Cells["A2"].Text);
        Assert.Empty(signals.Tables);
        Assert.NotNull(signals.Cells["G1"].Hyperlink);
    }

    [Fact]
    public void Movers_compare_share_and_require_measurement_in_both_crawls()
    {
        var old = Login();
        var current = Login();
        old.Pages[0].IndexablePageRank = 6;
        old.Pages[1].IndexablePageRank = 2;
        current.Pages[0].IndexablePageRank = .75;
        current.Pages[1].IndexablePageRank = .25;
        Assert.Empty(DiffBuilder.Compare(old, current).Movers);
        current.Pages[1].IndexablePageRank = .75;
        var changes = DiffBuilder.Compare(old, current).Movers;
        Assert.Equal(2, changes.Count);
        Assert.Equal(-.25, changes.Single(m => m.Url == Site + "/login").Delta, 6);
        current.Pages[0].IndexablePageRank = 0;
        Assert.DoesNotContain(DiffBuilder.Compare(old, current).Movers, m => m.Url == Site + "/login");
    }

    private static ExcelPackage Export(RunSnapshot run, IReadOnlyList<HistoryRow> history, int limit)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            ExcelReport.WriteCopies(run, [path], history: history, dataRowsPerSheet: limit);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally { File.Delete(path); }
    }
}
