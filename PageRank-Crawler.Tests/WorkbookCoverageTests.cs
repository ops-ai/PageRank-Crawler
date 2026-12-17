using OfficeOpenXml;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Tests;

public class WorkbookCoverageTests
{
    private const string Url = "https://example.org/Store";

    private static RunSnapshot Complete() => new()
    {
        Host = "example.org", EvidenceVersion = MappingCatalog.Version, PhaseTwoVersion = PhaseTwoCatalog.Version,
        PhaseTwoOptions = new(false, false, false, false, false), OptionalImports = new(), Visibility = new(),
        Pages = [new() { Url = Url, StatusCode = 200 }]
    };

    private static void Check(RunSnapshot run, Action<ExcelWorksheets> verify)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.Write(run, path);
            using var book = new ExcelPackage(new FileInfo(path));
            var sheets = book.Workbook.Worksheets;
            Assert.DoesNotContain(sheets, s => s.Name.StartsWith("Phase", StringComparison.OrdinalIgnoreCase));
            var links = sheets["Crawl Summary"].Cells.Select(c => c.Hyperlink).OfType<ExcelHyperLink>();
            Assert.Equal(sheets.Where(s => s.Name != "Crawl Summary").Select(s => $"'{s.Name}'!A1"),
                links.Select(l => l.ReferenceAddress));
            verify(sheets);
        }
        finally { folder.Delete(true); }
    }

    private static ExcelRange Value(ExcelWorksheet sheet, int row, string column)
    {
        var index = Enumerable.Range(1, sheet.Dimension.End.Column).Single(i => sheet.Cells[1, i].Text == column);
        return sheet.Cells[row, index];
    }

    [Fact]
    public void Reference_counts_do_not_multiply_samples()
    {
        var run = Complete();
        var shared = PhaseTwoCatalog.Rows.GroupBy(r => r.Metric).First(g => g.Count() > 1);
        var metric = shared.Key.Split('.', 2);
        for (var i = 0; i < 13; i++)
        {
            var observation = EvidenceRecord.At(metric[0], $"subject-{i}", "fixture");
            observation.Put(metric[1], i);
            run.Pages[0].Study.Add(observation);
        }
        Check(run, sheets =>
        {
            var fields = sheets["Field Reference"];
            var samples = sheets["Measurement Samples"];
            var definitionCount = fields.Dimension.End.Row - 1;
            var importMappingCount = sheets["Data Sources"].Dimension.End.Row - 1;
            var sampleCount = samples.Dimension.End.Row - 1;
            Assert.Equal(980, definitionCount);
            Assert.Equal(11, importMappingCount);
            Assert.Equal(12, sampleCount);
            Assert.Equal(shared.Count(), fields.Cells.Count(c => c.Text == shared.Key));
            Assert.Contains(fields.Cells, c => c.Text == "asset inspection disabled");
            Assert.Contains(sheets["Data Sources"].Cells, c => c.Text == "input not supplied");
            Assert.Equal("13", Value(samples, 2, "Observations").Text);
            Assert.Equal("0", Value(samples, 2, "Value").Text);
            Assert.Equal("sampled", Value(samples, 2, "Coverage").Text);
        });
    }

    [Fact]
    public void Legacy_and_enriched_reports_keep_raw_issues_and_distinguish_missing_performance()
    {
        var run = new RunSnapshot { Pages = [new() { Url = Url }] };
        Check(run, sheets =>
        {
            foreach (var name in new[] { "Field Reference", "Measurement Samples", "Data Sources", "Visibility",
                "GSC Pages", "Link Suggestions", "CrUX Observations", "Merchant Offers", "Registry Events" })
                Assert.Null(sheets[name]);
            Assert.Contains("keyword", sheets["Keyword Coverage"].Cells["A1"].Text);
            Assert.Empty(Value(sheets["Page Stats"], 2, "Clicks").Text);
        });
        run.GscImported = true;
        run.Gsc = new() { Source = "fixture.csv" };
        run.Pages[0].CoverageState = "inspection only";
        run.Pages.Add(new() { Url = Url + "2", HasSearchPerformanceRow = true });
        run.Pages.Add(new() { Url = Url + "3", Impressions = 12 });
        run.Issues.Add(new() { Code = "high-pagerank-low-impressions", Url = Url, Detail = "raw", Priority = 0.75 });
        Check(run, sheets =>
        {
            Assert.Equal(4, sheets["Needs Review"].Dimension.End.Row);
            var summary = sheets["Crawl Summary"];
            var clicks = summary.Cells.Single(c => c.Text == "Clicks on those URLs");
            Assert.Equal("Unavailable", summary.Cells[clicks.Start.Row, 2].Text);
            var issue = summary.Cells.Single(c => c.Text == "high-pagerank-low-impressions");
            Assert.Contains("unmeasured", summary.Cells[issue.Start.Row, 3].Text);
            foreach (var name in new[] { "Issue Detail", "Opportunities" })
            {
                Assert.Equal("raw", Value(sheets[name], 2, "Detail").Text);
                Assert.Equal("0.75", Value(sheets[name], 2, "Priority").Text);
                Assert.Contains("unmeasured", Value(sheets[name], 2, "Decision").Text);
            }
            foreach (var name in new[] { "GSC Pages", "Page Stats" })
            {
                Assert.Empty(Value(sheets[name], 2, "Clicks").Text);
                Assert.Equal("0", Value(sheets[name], 3, "Clicks").Text);
                Assert.Equal("12", Value(sheets[name], 4, "Impressions").Text);
            }
        });
    }

    [Fact]
    public void Source_inventory_preserves_all_28_reports_and_conditional_sections()
    {
        var destinations = new Dictionary<string, string>
        {
            ["Summary"] = "Crawl Summary", ["Issues"] = "Issue Detail",
            ["Visibility Checks"] = "Visibility", ["Visibility Findings"] = "Visibility Findings",
            ["Phase 3 Fields"] = "Data Sources", ["Phase 2 Fields"] = "Field Reference",
            ["Mapping Index"] = "Field Reference", ["Phase 2 Samples"] = "Measurement Samples",
            ["Crawl Evidence"] = "Crawl Evidence", ["Template Findings"] = "Content",
            ["Raw vs Rendered"] = "Raw vs Rendered", ["Page Stats"] = "Page Stats",
            ["Inbound Links"] = "Internal Links", ["Outbound Links"] = "Internal Links",
            ["Link Suggestions"] = "Link Suggestions", ["Keywords Used"] = "Keyword Coverage",
            ["Keyword Targeting"] = "Keyword Targeting", ["Keywords in links"] = "Keyword Coverage",
            ["Keywords in headings"] = "Keyword Coverage", ["Keywords in meta tags"] = "Keyword Coverage",
            ["Keywords in img alt"] = "Keyword Coverage", ["Keywords in content"] = "Keyword Coverage",
            ["Robots Blocked"] = "Robots Blocked", ["Redirects and Canonicals"] = "Redirects & Canonicals",
            ["Orphans"] = "Orphan Pages", ["Crawl Traps"] = "Crawl Traps",
            ["Near Duplicates"] = "Near Duplicates", ["Structured Data"] = "Structured Data"
        };
        Assert.Equal(28, destinations.Count);
        var run = Complete();
        run.Pages[0].Diagnostics = new() { Template = "store", Findings = ["long-title"] };
        run.Pages[0].TitleDiffers = true;
        run.Pages[0].RawTitle = "Before";
        run.Visibility!.Add(1, Url, DateTimeOffset.UnixEpoch, VisibilityReport.Missing, "fixture", "unknown");
        run.Links = [new() { From = Url, To = Url, Count = 3 }, new() { From = Url, To = "https://other.org/", External = true }];
        run.Issues = [new() { Code = "missing-title", Url = Url }, new() { Code = "missing-title", Url = Url, Detail = "second raw issue" }];
        run.Suggestions.Add(new() { FromUrl = Url, ToUrl = Url + "2" });
        run.KeywordHits.Add(new() { Keyword = "store", Url = Url, AnchorHits = 2, HeadingHits = 3,
            H1Hits = 1, TitleHits = 4, MetaHits = 2, ImgAltHits = 5, BodyCount = 7, Score = 99 });
        run.OptionalImports = new() { MerchantFile = "offers.csv", CruxFile = "crux.json", RdapFile = "rdap.json" };
        run.GscImported = true;
        Check(run, sheets =>
        {
            foreach (var name in destinations.Values.Concat(new[] { "CrUX Observations", "Registry Events",
                "Merchant Offers", "GSC Breakdown Sample", "Query Coverage Sample", "Title Match", "GSC Pages",
                "GSC Queries", "Opportunities" }))
                Assert.NotNull(sheets[name]);
            var id = sheets["Needs Review"].Cells["F5"].Text;
            Assert.StartsWith("SEO-", id);
            Assert.Equal(id, Value(sheets["Issue Detail"], 2, "ID").Text);
            Assert.Equal(id, Value(sheets["Issue Detail"], 3, "ID").Text);
            Assert.Equal(1, Value(sheets["Visibility"], 2, "Missing").GetValue<int>());
            Assert.Equal(DateTimeOffset.UnixEpoch.ToString("O"), Value(sheets["Visibility Findings"], 2, "ObservedAt").Text);
            Assert.Equal(Url, Value(sheets["Content"], 2, "ExampleUrl").Text);
            Assert.Equal("Before", Value(sheets["Raw vs Rendered"], 2, "RawTitle").Text);
            Assert.Equal("1", Value(sheets["Internal Links"], 2, "Links").Text);
            Assert.Equal("2", Value(sheets["Internal Links"], 3, "Links").Text);
            Assert.Equal("3", Value(sheets["Link Detail"], 2, "Count").Text);
            var keywords = sheets["Keyword Coverage"];
            Assert.Equal(new[] { "99", "2", "4", "6", "5", "7" },
                Enumerable.Range(2, 6).Select(r => Value(keywords, r, "Score").Text));
            Assert.Contains(sheets["Data Sources"].Cells, c => c.Text == "offers.csv");
            Assert.Contains(sheets["Data Sources"].Cells, c => c.Text == "no matching observation");
        });
    }
}
