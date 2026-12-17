using OfficeOpenXml;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public sealed class LocalIntentSheetTests
{
    private static readonly NeighborhoodArea North = new("n1", "Columbus", "OH", "US", "Short North",
        40, -83, "Survey", new(2026, 1, 1)) { Selected = true };
    private const string Branch = Site + "/branch";

    private static RunSnapshot Library()
    {
        var run = Run();
        run.Pages.Add(new()
        {
            Url = Branch, Canonical = Branch, Indexable = true, StatusCode = 200,
            Study = [
                new() { Kind = "location", Values = new() { ["name"] = "Library" } },
                new() { Kind = "locationGeo", Values = new() { ["latE7"] = "400000000", ["lngE7"] = "-830000000" } },
                new() { Kind = "address", Values = new() { ["street"] = "1 High St", ["locality"] = "Columbus",
                    ["region"] = "OH", ["countryCode"] = "US" } }]
        });
        return run;
    }

    private static ExcelPackage Export(RunSnapshot run, NeighborhoodInputs inputs)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        try
        {
            ExcelReport.WriteCopies(run, [path], inputs, dataRowsPerSheet: 1);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally { File.Delete(path); }
    }

    private static ExcelRange Field(ExcelWorksheet sheet, string name) =>
        sheet.Cells[5, sheet.Tables[0].Columns[name].Position + 1];

    [Theory]
    [InlineData(true, "Cities", "City Queries", "library Columbus")]
    [InlineData(false, "Neighborhoods", "Neighborhood Queries", "library Short North Columbus")]
    public void Scopes_remain_separate_and_link_to_their_own_rows(bool cities, string tab, string queries, string target)
    {
        var run = Library();
        run.Keywords = [target, "library near me"];
        run.GscImported = true;
        run.Gsc = new() { Source = "fixture", StartDate = "2026-01-01", EndDate = "2026-01-31" };
        run.Queries = [
            new() { Query = target, Clicks = 2, Impressions = 10, Position = 3 },
            new() { Query = target, Clicks = 0, Impressions = 8, Page = Branch },
            new() { Query = target + " OH", Clicks = 4, Impressions = 30, Position = 7 }];
        using var book = Export(run, cities ? new() { Mode = LocationMode.Cities } : new() { Areas = [North] });
        var sheets = book.Workbook.Worksheets;
        var summary = sheets[tab];
        Assert.Equal("High", Field(summary, "Opportunity").Text);
        Assert.Equal(target, Field(summary, "Target keywords").Text);
        Assert.Contains("library near", Field(summary, "Suggested keywords").Text);
        Assert.Contains("columbus", Field(summary, "Suggested URL").Text);
        Assert.Equal(40, Field(summary, "Property impressions").GetValue<int>());
        Assert.Equal(6, Field(summary, "Property clicks").GetValue<int>());
        Assert.Equal(6d, Field(summary, "Property avg. position").Value);
        Assert.Equal(8, Field(summary, "Page impressions").GetValue<int>());
        Assert.Equal("0", Field(summary, "Page clicks").Text);
        Assert.Null(Field(summary, "Page avg. position").Value);
        Assert.Contains($"'{queries}'", Field(summary, "Property queries").Formula);
        Assert.Contains($"'{queries} 2'", Field(summary, "Page queries").Formula);
        Assert.Contains($"'{tab}'", Field(sheets[queries + " 3"], "Return").Formula);
        Assert.Contains("INT(INDEX(", Field(sheets[queries + " 3"], "Return").Formula);
        Assert.Equal(Branch, Field(sheets[queries + " 2"], "Page URL").Text);
        Assert.Null(Field(sheets[queries + " 2"], "Average position").Value);
        Assert.Contains("2026-01-31", Field(sheets[queries], "Source and window").Text);
    }

    [Fact]
    public void Many_overlapping_neighborhoods_keep_a_readable_decision_row()
    {
        var inputs = new NeighborhoodInputs
        {
            Areas = Enumerable.Range(0, 32).Select(i => North with { Id = $"n{i}", Name = $"Local district {i}" }).ToArray()
        };
        using var book = Export(Library(), inputs);
        var sheet = book.Workbook.Worksheets["Neighborhoods"];
        Assert.Contains("+26 more", Field(sheet, "Competing neighborhoods").Text);
        Assert.True(sheet.Row(5).Height < 220);
    }

    [Fact]
    public void Unmeasured_targets_retain_discovery_evidence_and_real_distance()
    {
        var run = Library();
        run.Keywords = ["library Short North Columbus", "library near me", "books near me", "magazines near me",
            "research near me", "newspapers near me", "courses near me", "workshops near me"];
        var inputs = new NeighborhoodInputs
        {
            LocationCount = 4, RadiusMiles = 7, DiscoveryNote = "Two reference points from survey.",
            Areas = [North with { Id = "n2", Name = "East" }, North]
        };
        using var book = Export(run, inputs);
        var sheets = book.Workbook.Worksheets;
        var area = sheets["Neighborhoods"];
        Assert.Equal("Short North", Field(area, "Neighborhood").Text);
        Assert.Equal("Medium", Field(area, "Opportunity").Text);
        var suggestions = Field(area, "Suggested keywords").Text.Split('\n');
        Assert.Equal(6, suggestions.Length);
        Assert.Equal("+2 more", suggestions[^1]);
        Assert.Equal("Low", Field(sheets["Neighborhoods 2"], "Opportunity").Text);
        Assert.Equal("Survey", Field(area, "Discovery source").Text);
        Assert.Equal("3", Field(area, "Shortfall").Text);
        Assert.Contains("East [n2]", Field(area, "Competing neighborhoods").Text);
        Assert.Contains(Branch, Field(area, "Nearest location").Text);
        Assert.Equal(0d, Field(area, "Miles").Value);
        Assert.Null(Field(area, "Property impressions").Value);
        Assert.Null(sheets["Neighborhood Queries"]);
        Assert.Contains(sheets["Crawl Summary"].Cells, c => c.Text == inputs.DiscoveryNote);
        Assert.Contains(sheets, s => s.Name.StartsWith("Keyword Targeting") &&
            s.Cells["A2"].Text == "library short north columbus");
    }

    [Fact]
    public void Empty_discovery_explains_the_gap_without_inventing_rows()
    {
        using var book = Export(Run(), new() { DiscoveryNote = "No coordinates in this crawl." });
        var sheets = book.Workbook.Worksheets;
        Assert.Contains("No matching", sheets["Neighborhoods"].Cells["A2"].Text);
        Assert.Empty(sheets["Neighborhoods"].Tables);
        Assert.Contains(sheets["Crawl Summary"].Cells, c => c.Text == "No coordinates in this crawl.");
        Assert.Null(sheets["Neighborhood Queries"]);
    }
}
