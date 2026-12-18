using OfficeOpenXml;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public sealed class SearchWorkbookTests
{
    [Fact]
    public void Replay_configures_brands_destinations_and_priority_pages_without_inventing_csv_landing_pages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(root.FullName, "plan.json");
            var path = Path.Combine(root.FullName, "out.xlsx");
            File.WriteAllText(file, """
                {"brands":["Gym Co"],"ambiguousBrands":["gym club"],
                 "targets":{"gym near me":"https://example.test/Store"},
                 "priorityUrls":["https://example.test/Store"]}
                """);
            var options = ReportOptions.Parse(new(), ["--search-plan",file]);
            var current = Run();
            current.GscImported = true;
            current.Gsc = new() { Csv = new(), StartDate = "2026-09-01", EndDate = "2026-09-28" };
            current.Gsc.Csv.Filters.Add(new("Search type", "Web (text-based)"));
            current.Queries.Add(new() { Query = "gym near me", Impressions = 320, Position = 4.99, Clicks = 12 });
            var inputs = SearchInputs.Load(options, current);
            ExcelReport.WriteCopies(current, [path], new() { Search = inputs });
            using var book = new ExcelPackage(new FileInfo(path));
            var sheets = book.Workbook.Worksheets;
            Assert.Equal("Search Targets", sheets.ElementAt(6).Name);
            var target = sheets["Search Targets"];
            Assert.Equal("gym near me", target.Cells["A5"].Text);
            Assert.Equal("Unbranded", target.Cells["B5"].Text);
            Assert.Equal("Push for #1", target.Cells["C5"].Text);
            Assert.Equal("", target.Cells["H5"].Text);
            Assert.Equal(Site + "/Store", target.Cells["I5"].Text);
            Assert.NotNull(sheets["Launch Checks"]);
            Assert.Contains("No paired", sheets["Ranking Pages"].Cells["A1"].Text);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Preserve_production_evidence_while_testing_staging_targets_and_unreachable_active_stores()
    {
        var earlier = Run();
        earlier.GscImported = true;
        earlier.Gsc = new() { StartDate = "2026-02-01", EndDate = "2026-02-28",
            PreviousStartDate = "2026-01-04", PreviousEndDate = "2026-01-31" };
        earlier.Queries.Add(new() { Query = "local gym", Page = Site + "/Gym", Impressions = 45, Position = 5 });
        earlier.PropertyQueries.Add(new() { Query = "local gym", Impressions = 51, Clicks = 5, Position = 4.5 });
        earlier.PreviousPropertyQueries.Add(new() { Query = "local gym", Impressions = 55, Clicks = 3, Position = 7.5 });
        var stage = Run();
        stage.Host = "staging.example.test";
        stage.StartUrl = "https://staging.example.test/";
        var url = stage.StartUrl + "Gym";
        stage.Pages.Add(new() { Url = url, StatusCode = 200, Indexable = true });
        stage.KeywordHits.Add(new() { Url = url, Keyword = "local gym", TitleHits = 1 });
        var missing = stage.StartUrl + "missing";
        var inputs = new NeighborhoodInputs
        {
            Search = new() { Baseline = earlier, Brands = ["Test brand"] },
            Stores = [new("missing", "test", missing, "1 Main St", true, stage.CrawledAt, "Owner")]
        };
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            ExcelReport.WriteCopies(stage, [path], inputs);
            using var book = new ExcelPackage(new FileInfo(path));
            var sheets = book.Workbook.Worksheets;
            var target = sheets["Search Targets"];
            Assert.Equal(Site + "/Gym", target.Cells["H5"].Text);
            Assert.Equal(url, target.Cells["I5"].Text);
            Assert.DoesNotContain("Mismatch", target.Cells["J5"].Text);
            Assert.Equal(51, target.Cells["D5"].GetValue<int>());
            Assert.Equal(-3, target.Cells["M5"].GetValue<double>());
            Assert.Equal(45, sheets["Ranking Pages"].Cells["D2"].GetValue<int>());
            Assert.Contains(sheets["Launch Checks"].Cells, c => c.Text == missing);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("""{"brands":[""]}""")]
    [InlineData("""{"priorityUrls":["https://evil.test/"]}""")]
    [InlineData("""{"targets":{"foo":"javascript:alert(1)"}}""")]
    [InlineData("""{"badField":true}""")]
    public void Rejects_unusable_configuration(string json)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json);
            var options = ReportOptions.Parse(new(), ["--search-plan",file]);
            Assert.Throws<InvalidDataException>(() => SearchInputs.Load(options, Run()));
        }
        finally { File.Delete(file); }
    }
}
