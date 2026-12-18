using OfficeOpenXml;
using PageRank_Crawler.Analysis;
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
        run.Pages[2].IndexablePageRank = 500;
        run.Pages.Add(new() { Url = Site + "/search", GscOnly = true, HasSearchPerformanceRow = true, Clicks = 12,
            PageRank = 100, Indexable = true, IndexablePageRank = 100 });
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
        Assert.Equal(100d, first.Cells["C5"].Value);
        Assert.Equal(.32 / .77, first.Cells["D5"].GetValue<double>(), 12);
        Assert.Contains("%", first.Cells["D5"].Text);
        Assert.Equal("1", first.Cells["E5"].Text);
        Assert.Equal(100d, first.Cells["F5"].Value);
        Assert.Equal(1d, first.Cells["G5"].Value);
        Assert.Contains("%", first.Cells["G5"].Text);
        Assert.Equal(.32, Value(first, 5, "PageRank (raw)").Value);
        Assert.Equal(.00000032, Value(first, 5, "Indexable PageRank (raw)").Value);
        Assert.Contains("32", Value(first, 5, "Indexable PageRank (raw)").Text);
        Assert.Contains("Unknown", Value(first, 5, "Raw source").Text);
        Assert.Contains("Unknown", Value(first, 5, "Indexable source").Text);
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
        Assert.Equal(.13 / .32 * 100, sheets["PageRank 2"].Cells["C5"].GetValue<double>(), 12);
        Assert.Equal(.13 / .77, sheets["PageRank 2"].Cells["D5"].GetValue<double>(), 12);
        foreach (var column in new[] { "E", "F", "G", "J", "K" })
            Assert.Null(sheets["PageRank 2"].Cells[column + "5"].Value);
        Assert.Null(sheets["PageRank 2"].Cells["A6"].Value);
        Assert.Null(sheets["PageRank 2"].Cells["C6"].Value);
        Assert.Null(sheets["PageRank 4"]);
        Assert.Null(Value(sheets["GSC Pages"], 3, "IndexablePageRank").Value);
        foreach (var column in new[] { "PageRank", "IndexablePageRank" })
            Assert.Null(Value(sheets["Page Stats 4"], 2, column).Value);
    }

    [Fact]
    public void Missing_invalid_and_ineligible_scores_do_not_enter_either_denominator()
    {
        var pages = new[] { 0, -1, double.NaN, double.NegativeInfinity, double.PositiveInfinity }.Select(score =>
            new SnapshotPage { PageRank = score, Indexable = true, IndexablePageRank = score }).ToArray();
        var empty = new PageRankDisplay(pages);
        foreach (var page in pages)
        {
            Assert.Null(empty.Raw(page));
            Assert.Null(empty.Indexable(page));
        }
        var raw = new SnapshotPage { PageRank = double.MaxValue, IndexablePageRank = 48 };
        var other = new SnapshotPage { PageRank = double.MaxValue, Indexable = true, IndexablePageRank = 2 };
        var indexable = new SnapshotPage { Indexable = true, IndexablePageRank = 6 };
        var display = new PageRankDisplay([.. pages, raw, other, indexable]);
        Assert.Equal(.5, display.Raw(raw)!.Share);
        Assert.Null(display.Raw(indexable));
        Assert.Null(display.Indexable(raw));
        Assert.Equal(.25, display.Indexable(other)!.Share);
        Assert.Equal(2, display.Indexable(other)!.Rank);
        Assert.Equal(100d, display.Indexable(indexable)!.Score);
    }

    [Fact]
    public async Task Rescaled_engine_results_keep_ranks_scores_and_shares_after_snapshot_and_workbook_replay()
    {
        var home = Site + "/";
        var a = Site + "/a";
        var b = Site + "/b";
        var run = new CrawlAnalyzer(new()).Analyze(new()
        {
            Host = "example.test", StartUrl = home,
            Pages = [
                new() { Url = home, StatusCode = 200, Links = [new() { From = home, To = a }, new() { From = home, To = b }] },
                new() { Url = a, StatusCode = 200, Links = [new() { From = a, To = home }] },
                new() { Url = b, StatusCode = 200, Links = [new() { From = b, To = home }] }
            ]
        }, []);
        using var local = Export(run, 2);
        // Supply scaled scores at the Neo4j boundary without requiring a running database.
        var scores = run.Pages.ToDictionary(page => page.Url, page => (page.PageRank * 148, page.IndexablePageRank * 137));
        CrawlAnalyzer.ApplyScores(run, scores, []);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await RunSnapshotStore.SaveAsync(run, folder.FullName, default, updateLatest: false);
            var replay = RunSnapshotStore.Load(Path.Combine(folder.FullName, "snapshot.json"));
            using var neo = Export(replay, 2);
            foreach (var (sheet, row, rank) in new[] { ("PageRank", 5, 1), ("PageRank", 6, 2), ("PageRank 2", 5, 2) })
            {
                var before = local.Workbook.Worksheets[sheet];
                var after = neo.Workbook.Worksheets[sheet];
                Assert.Equal(rank, after.Cells[row, 1].GetValue<int>());
                Assert.Equal(rank, after.Cells[row, 5].GetValue<int>());
                Assert.Equal(before.Cells[row, 2].Text, after.Cells[row, 2].Text);
                for (int column = 3; column <= 7; column++)
                    Assert.Equal(before.Cells[row, column].GetValue<double>(), after.Cells[row, column].GetValue<double>(), 10);
                var original = scores[after.Cells[row, 2].Text];
                Assert.Equal(original.Item1, Value(after, row, "PageRank (raw)").GetValue<double>(), 10);
                Assert.Equal(original.Item2, Value(after, row, "Indexable PageRank (raw)").GetValue<double>(), 10);
                foreach (var source in new[] { "Raw source", "Indexable source" })
                {
                    Assert.Equal("Local", Value(before, row, source).Text);
                    Assert.Equal("Neo4j", Value(after, row, source).Text);
                }
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Neo4j_without_links_preserves_the_local_raw_source()
    {
        var page = new SnapshotPage { Url = Site, PageRank = 1, PageRankSource = "Local", Indexable = true };
        var run = Run();
        run.Pages.Add(page);
        CrawlAnalyzer.ApplyScores(run, new Dictionary<string, (double, double)> { [Site] = (1, .15) }, [],
            rawPageRankComputed: false);
        Assert.Equal("Local", page.PageRankSource);
        Assert.Equal("Neo4j", page.IndexablePageRankSource);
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

    [Fact]
    public void Competition_uses_exact_distinct_indexable_title_or_H1_evidence_in_every_sheet()
    {
        var run = Run();
        const string term = "wash \"north\"";
        const string a = Site + "/A", b = Site + "/B", other = Site + "/other";
        run.Pages = [new() { Url = Site, Indexable = true }, new() { Url = a, Indexable = true },
            new() { Url = b, Indexable = true }, new() { Url = other }];
        run.KeywordHits = [
            new() { Keyword = term, Url = Site, Score = 90, UrlHits = 1 },
            new() { Keyword = term, Url = other, TitleHits = 1 },
            new() { Keyword = term, Url = b, H1Hits = 1 },
            new() { Keyword = term, Url = a, TitleHits = 1 },
            new() { Keyword = term, Url = b, TitleHits = 1 },
            new() { Keyword = term.ToUpperInvariant(), Url = Site, TitleHits = 1 }
        ];
        run.Issues = [new() { Code = "keyword-cannibalization", Url = Site, Detail = $"{term} is targeted by {b}, {a}" }];
        var f = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal(term, f.Subject);
        Assert.Equal([a, b], f.PageUrls);
        Assert.Contains("intent", f.Action);
        Assert.Single(f.Issues);
        run.KeywordHits.Reverse();
        run.Pages.Reverse();
        run.Issues[0].Detail = $"{term} is targeted by {a}, {b}";
        var reversed = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal(f.Id, reversed.Id);
        Assert.Equal(f.Evidence.ToArray(), reversed.Evidence);
        using var book = Export(run);
        var sheets = book.Workbook.Worksheets;
        Assert.Equal("2", sheets["Needs Review"].Cells["D5"].Text);
        Assert.Equal("2", Value(sheets["Keyword Targeting"], 2, "CompetingPages").Text);
        Assert.Equal(2, sheets["Issue Detail"].Dimension.End.Row);
        Assert.Equal(Site, Value(sheets["Issue Detail"], 2, "Url").Text);
        Assert.Equal(6, sheets["Affected Pages"].Dimension.End.Row);
        Assert.Equal(a, sheets["Affected Pages"].Cells["C5"].Text);
        Assert.Equal(b, sheets["Affected Pages"].Cells["C6"].Text);
        for (int i = 5; i <= 8; i++)
            Assert.Equal(sheets["PageRank"].Cells[i, 2].Text is a or b ? f.Id : "",
                Value(sheets["PageRank"], i, "Evidence IDs").Text);
        Assert.Equal(2, Assert.Single(FindingHistory.Compare(run, [])).ObservedPages);

        run.KeywordHits.Clear();
        var legacy = Assert.Single(FindingBuilder.Build(run));
        Assert.Empty(legacy.PageUrls);
        Assert.Contains("unavailable", Assert.Single(legacy.Evidence).Limit);
    }

    [Fact]
    public void Missing_scores_are_unknown_in_decisions_and_legacy_high_rank_rows_are_coverage_only()
    {
        var run = Run();
        run.GscImported = true;
        run.Pages = [new() { Url = Site, Indexable = true, HasSearchPerformanceRow = true }];
        run.Issues = [new() { Code = "high-pagerank-low-impressions", Url = Site },
            new() { Code = "missing-title", Url = Site }];
        var ranked = Assert.Single(FindingPriority.Rank(run, FindingBuilder.Build(run)));
        Assert.Null(ranked.SourcePageRank);
        Assert.Contains("PageRank unknown", ranked.Explanation);
        using var book = Export(run);
        foreach (var name in new[] { "Issue Detail", "Opportunities" })
            Assert.Contains("Coverage only", Value(book.Workbook.Worksheets[name], 2, "Decision").Text);
    }

    [Fact]
    public void Empty_page_rank_still_explains_scores()
    {
        using var book = Export(Run());
        var sheet = book.Workbook.Worksheets["PageRank"];
        Assert.Contains("No crawl URLs", sheet.Cells["A2"].Text);
        Assert.Contains("Google", sheet.Cells["A2"].Text);
        Assert.Contains("Indexable PageRank", sheet.Cells["A3"].Text);
    }

    [Fact]
    public void An_unscored_target_is_not_a_measured_low_rank_page()
    {
        var run = Run();
        run.Pages = [new() { Url = Site, Indexable = true }, .. Enumerable.Range(1, 4).Select(i =>
            new SnapshotPage { Url = Site + "/" + i, Indexable = true, IndexablePageRank = .25 })];
        run.KeywordHits.Add(new() { Keyword = "wash", Url = Site, TitleHits = 1 });
        Analysis.IssueDetector.RefreshRankIssues(run, ["wash"]);
        Assert.Empty(run.Issues);
        run.Issues.Add(new() { Code = "keyword-on-low-pagerank-page", Url = Site, Detail = "\"wash\" is targeted here" });
        Assert.Empty(FindingBuilder.Build(run));
        using var book = Export(run);
        Assert.Contains("Coverage only", Value(book.Workbook.Worksheets["Issue Detail"], 2, "Decision").Text);
    }
}
