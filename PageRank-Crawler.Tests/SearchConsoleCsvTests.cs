using System.Net;
using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Reporting;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class SearchConsoleCsvTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pagerank-gsc-" + Guid.NewGuid().ToString("N"));

    public SearchConsoleCsvTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "Pages.csv"), """
            Top pages,Clicks,Impressions,CTR,Position
            https://example.com/locations/dallas/,120,"1,500",8%,4.2
            https://example.com/locations/dallas,3,40,7.5%,6
            https://www.example.com/old,9,300,3%,11.5
            https://intranet.example.org/hr,5,50,10%,2

            """);
        File.WriteAllText(Path.Combine(_directory, "Queries.csv"), "Top queries,Clicks,Impressions,CTR,Position\r\n"
            + "book shop near me,10,400,2.5%,8.48\r\n"
            + "\"bread, butter and \"\"jam\"\"\",1,25,4%,12\r\n");
        File.WriteAllText(Path.Combine(_directory, "Chart.csv"), """
            Date,Clicks,Impressions,CTR,Position
            2026-09-11,60,900,6.67%,6.1
            2026-09-10,70,1000,7%,6.2
            """);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private void Export(string file, string contents) => File.WriteAllText(Path.Combine(_directory, file), contents);

    private RunSnapshot Join()
    {
        var normalizer = new UrlNormalizer(new Uri("https://example.com/"));
        var import = SearchConsoleCsvReader.Read(_directory);
        var snapshot = new RunSnapshot
        {
            Host = "example.com",
            StartUrl = "https://example.com/",
            Gsc = GscInsights.KeepCrawledHosts(import, normalizer),
            Pages = [new() { Url = "https://example.com/", Indexable = true, IndexablePageRank = 0.5, StatusCode = 200 }]
        };
        GscInsights.Apply(snapshot, import, new GscConfig { LowImpressionThreshold = 10, StrikingDistanceMinImpressions = 10 }, normalizer, []);
        return JsonSerializer.Deserialize<RunSnapshot>(JsonSerializer.Serialize(snapshot))!;
    }

    private ExcelPackage Workbook(RunSnapshot snapshot)
    {
        var path = Path.Combine(_directory, "report.xlsx");
        ExcelReport.Write(snapshot, path);
        return new ExcelPackage(new FileInfo(path));
    }

    private static string Summary(ExcelWorksheets sheets, string label)
    {
        var sheet = sheets["Crawl Summary"];
        return sheet.Cells[sheet.Cells.Single(cell => cell.Text == label).Start.Row, 2].Text;
    }

    [Fact]
    public void Seven_files_keep_property_filters_breakdowns_and_host_totals_distinct_on_replay()
    {
        Export("Filters.csv", "Filter,Value\nSearch type,Web (text-based)\nDate,Last 3 months");
        Export("Countries.csv", "Country,Clicks,Impressions,CTR,Position\nCanada,90,900,10%,2.2");
        Export("Devices.csv", "Device,Clicks,Impressions,CTR,Position\nMobile,130,1900,6.84%,5");
        Export("Search appearance.csv", "Search Appearance,Clicks,Impressions,CTR,Position");

        var run = Join();
        Assert.Equal(4, run.SearchBreakdowns.Count);
        Assert.All(run.SearchBreakdowns, row => { Assert.Null(row.Page); Assert.Equal("web", row.SearchType); });
        Assert.Equal(2, run.Gsc!.PageRows);
        Assert.Equal(2, run.Gsc.OtherHosts.Count);
        Assert.Equal(130, run.Gsc.Clicks);
        Assert.Equal(1900, run.Gsc.Impressions);
        Assert.All(run.Queries, query => Assert.Empty(query.Page));
        Assert.Empty(run.QueryCoverage);
        Assert.Empty(run.TitleMatch);
        Assert.All(run.Pages, page => Assert.Null(page.LastObservedImpressionDate));
        using var workbook = Workbook(run);
        var sheets = workbook.Workbook.Worksheets;
        Assert.Equal("Web (text-based)", Summary(sheets, "Search type"));
        Assert.Equal("Last 3 months", Summary(sheets, "Date filter"));
        Assert.Equal("2026-09-10 to 2026-09-11", Summary(sheets, "Period"));
        Assert.Equal("Supplied, no rows", Summary(sheets, "Search appearance.csv"));
        Assert.Equal("130", Summary(sheets, "Clicks, whole property"));
        Assert.Equal("123", Summary(sheets, "Clicks on those URLs"));
        Assert.Equal("1540", Summary(sheets, "Impressions on those URLs"));
        Assert.Contains(sheets["GSC Queries"].Cells, c => c.Text == "Property");
        Assert.Contains(sheets["Opportunities"].Cells, c => c.Text == "Property");
        var breakdown = sheets["GSC Breakdown Sample"];
        var row = breakdown.Cells.Single(c => c.Text == "Canada").Start.Row;
        object Cell(string header) => breakdown.Cells[row, breakdown.Cells.Single(c => c.Text == header).Start.Column].Value;
        Assert.Equal("country", Cell("Dimension"));
        Assert.Equal("Property", Cell("Scope"));
        Assert.Equal("Countries.csv", Cell("Source"));
        Assert.Equal(0.1, Cell("Ctr"));
        Assert.Equal(2.2, Cell("Position"));
    }

    [Fact]
    public void Legacy_export_leaves_filters_unknown_and_optional_files_missing()
    {
        var run = Join();
        Assert.All(run.SearchBreakdowns, r => Assert.Equal("export filter unspecified", r.SearchType));
        using var book = Workbook(run);
        Assert.Equal("Missing", Summary(book.Workbook.Worksheets, "Search appearance.csv"));
        Assert.Equal("Missing", Summary(book.Workbook.Worksheets, "Filters.csv"));
    }

    [Fact]
    public void Non_web_appearance_rows_are_not_totals_and_missing_metrics_stay_blank()
    {
        File.Delete(Path.Combine(_directory, "Chart.csv"));
        Export("Filters.csv", "Filter,Value\nSearch type,Image\nDate,Last 7 days");
        Export("Search appearance.csv", "Search Appearance,Clicks,Impressions\nProduct snippets,0,25");
        var run = Join();
        var entry = Assert.Single(run.SearchBreakdowns);
        Assert.Equal("image", entry.SearchType);
        Assert.Equal("Product snippets", entry.Key);
        Assert.False(run.Gsc!.PropertyTotalsObserved);
        using var book = Workbook(run);
        var sheets = book.Workbook.Worksheets;
        Assert.Equal("Last 7 days", Summary(sheets, "Date filter"));
        Assert.DoesNotContain(sheets["Crawl Summary"].Cells, cell => cell.Text == "Clicks, whole property");
        var breakdown = sheets["GSC Breakdown Sample"];
        foreach (var header in new[] { "Ctr", "Position" })
            Assert.Null(breakdown.Cells[2, breakdown.Cells.Single(c => c.Text == header).Start.Column].Value);
    }

    [Fact]
    public void Only_measured_zero_is_a_low_impression_opportunity()
    {
        Assert.DoesNotContain(Join().Issues, i => i.Code == "high-pagerank-low-impressions");
        Export("Pages.csv", "Top pages,Clicks,Impressions,CTR,Position\nhttps://example.com/,0,0,0%,0");
        Assert.Contains(Join().Issues, i => i.Code == "high-pagerank-low-impressions");
    }

    [Fact]
    public void Workbook_caps_sample_but_keeps_all_rows_and_measured_zero_chart_totals()
    {
        Export("Chart.csv", "Date,Clicks,Impressions\n2026-09-10,0,0");
        Export("Countries.csv", "Country,Clicks,Impressions\n" +
            string.Join('\n', Enumerable.Range(1, 10000).Select(i => $"Region {i},0,0")));
        var run = Join();
        Assert.True(run.Gsc!.PropertyTotalsObserved);
        Assert.Equal(10001, run.SearchBreakdowns.Count);
        using var book = Workbook(run);
        var sheets = book.Workbook.Worksheets;
        Assert.Equal(10001, sheets["GSC Breakdown Sample"].Dimension.End.Row); // header + sample
        Assert.Equal("10000 rows", Summary(sheets, "Countries.csv"));
        Assert.Equal("0", Summary(sheets, "Clicks, whole property"));
        Assert.Equal("0", Summary(sheets, "Impressions, whole property"));
    }

    [Theory]
    [InlineData("Chart.csv", "Date,Clicks,Impressions\n2026-09-10,1,5\n2026-09-10,3,10")]
    [InlineData("Filters.csv", "Filter,Value\nSearch type,")]
    [InlineData("Pages.csv", "Top pages,Clicks,Impressions,CTR,Position\ninvalid,10,25,40%,5")]
    [InlineData("Chart.csv", "Date,Clicks,Impressions\n2026-09-10,,100")]
    [InlineData("Chart.csv", "Date,Clicks,Impressions\nnot-a-date,2,100")]
    [InlineData("Pages.csv", "Top pages,Clicks,Impressions,CTR,Position\nhttps://example.com/,0,NaN,0%,2")]
    [InlineData("Devices.csv", "Device,Clicks,Impressions\nDesktop,2,\"1,5\"")]
    [InlineData("Devices.csv", "Device,Clicks,Impressions\nDesktop,2,\"1,,500\"")]
    [InlineData("Devices.csv", "Device,Cost,Impressions\nDesktop,2,100")]
    [InlineData("Countries.csv", "Country,Clicks,Impressions\nCanada,0,-1")]
    [InlineData("Queries.csv", "Top queries,Clicks,Impressions,CTR,Position\nq,1,25,4%,bad")]
    public void Invalid_export_is_identified_instead_of_manufacturing_observed_zero(string file, string csv)
    {
        Export(file, csv);
        Assert.Contains(file, Assert.Throws<InvalidDataException>(() => SearchConsoleCsvReader.Read(_directory)).Message);
    }

    [Fact]
    public void Reads_pages_queries_and_the_period_from_an_export()
    {
        var import = SearchConsoleCsvReader.Read(_directory);

        Assert.Equal(4, import.Pages.Count);
        var dallas = import.Pages[0];
        Assert.Equal("https://example.com/locations/dallas/", dallas.Url);
        Assert.Equal(120, dallas.Clicks);
        Assert.Equal(1500, dallas.Impressions);
        Assert.Equal(0.08, dallas.Ctr, 6);
        Assert.Equal(4.2, dallas.Position, 6);

        Assert.Equal(2, import.Queries.Count);
        Assert.Equal("bread, butter and \"jam\"", import.Queries[1].Query);
        Assert.Equal("", import.Queries[1].Page);
        Assert.Equal(8.48, import.Queries[0].Position, 6);

        Assert.Equal("2026-09-10", import.StartDate);
        Assert.Equal("2026-09-11", import.EndDate);
        Assert.Equal(130, import.TotalClicks);
        Assert.Equal(1900, import.TotalImpressions);
        Assert.Empty(import.Inspections);
    }

    [Fact]
    public void Keeps_the_crawled_host_and_reports_the_others()
    {
        var import = SearchConsoleCsvReader.Read(_directory);
        var normalizer = new UrlNormalizer(new Uri("https://example.com/"), hostAliases: ["www.example.com"]);

        var summary = GscInsights.KeepCrawledHosts(import, normalizer);

        Assert.Equal(3, import.Pages.Count);
        Assert.DoesNotContain(import.Pages, page => page.Url.Contains("intranet", StringComparison.Ordinal));
        Assert.Equal(3, summary.PageRows);
        Assert.Equal(2, summary.QueryRows);
        Assert.False(summary.HasInspections);
        Assert.False(summary.QueriesHavePages);
        var other = Assert.Single(summary.OtherHosts);
        Assert.Equal("intranet.example.org", other.Host);
        Assert.Equal(1, other.Urls);
        Assert.Equal(5, other.Clicks);
    }

    [Fact]
    public void A_second_import_replaces_the_first()
    {
        var snapshot = new RunSnapshot
        {
            StartUrl = "https://example.com/",
            Pages = [new SnapshotPage { Url = "https://example.com/locations/dallas/", StatusCode = 200, Indexable = true, IndexableReason = "indexable" }]
        };
        var normalizer = new UrlNormalizer(new Uri("https://example.com/"));

        for (var run = 0; run < 2; run++)
        {
            var import = SearchConsoleCsvReader.Read(_directory);
            GscInsights.KeepCrawledHosts(import, normalizer);
            GscInsights.Apply(snapshot, import, new GscConfig(), normalizer, []);
        }

        Assert.Equal(2, snapshot.Pages.Count);
        Assert.Equal(120, snapshot.Pages.Single(page => !page.GscOnly).Clicks);
        var unreached = snapshot.Pages.Single(page => page.GscOnly);
        Assert.Equal("https://example.com/locations/dallas", unreached.Url);
        Assert.Equal(3, unreached.Clicks);
        Assert.Single(snapshot.Issues, issue => issue.Code == "gsc-page-not-crawled");
    }

    [Fact]
    public async Task Unreached_urls_get_their_live_status()
    {
        var snapshot = new RunSnapshot
        {
            Pages =
            [
                new SnapshotPage { Url = "https://example.com/crawled", StatusCode = 200 },
                new SnapshotPage { Url = "https://example.com/gone", GscOnly = true, Clicks = 7, Impressions = 90 },
                new SnapshotPage { Url = "https://example.com/store", GscOnly = true, Clicks = 2, Impressions = 30 }
            ],
            Issues =
            [
                new Issue { Code = "gsc-page-not-crawled", Url = "https://example.com/gone" },
                new Issue { Code = "gsc-page-not-crawled", Url = "https://example.com/store" }
            ]
        };
        var handler = new StubHandler(request =>
        {
            Assert.Equal("TestBot", request.Headers.UserAgent.ToString());
            if (request.RequestUri!.AbsolutePath == "/gone")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            var redirect = new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
            redirect.Headers.Location = new Uri("/store/", UriKind.Relative);
            return redirect;
        });
        using var http = new HttpClient(handler);

        await UnreachedUrlChecker.CheckAsync(snapshot, http, "TestBot", NullLogger.Instance, CancellationToken.None);

        Assert.Equal(2, handler.Requests);
        Assert.Equal(404, snapshot.Pages[1].StatusCode);
        Assert.Equal("7 clicks and 90 impressions on a URL the crawl did not reach. It returns 404.", snapshot.Issues[0].Detail);
        Assert.Equal(308, snapshot.Pages[2].StatusCode);
        Assert.Equal("https://example.com/store/", snapshot.Pages[2].FinalUrl);
        Assert.EndsWith("It redirects (308) to https://example.com/store/", snapshot.Issues[1].Detail);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _requests;

        public int Requests => _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public void Fails_clearly_when_the_folder_has_no_export()
    {
        var empty = Path.Combine(_directory, "empty");
        Directory.CreateDirectory(empty);

        Assert.Throws<FileNotFoundException>(() => SearchConsoleCsvReader.Read(empty));
        Assert.Throws<DirectoryNotFoundException>(() => SearchConsoleCsvReader.Read(Path.Combine(_directory, "missing")));
    }

    [Fact]
    public void Missing_scores_neither_qualify_nor_dilute_the_high_rank_threshold()
    {
        var run = new RunSnapshot();
        var source = new GscImport();
        foreach (var score in new[] { 0d, 0, 0, 0, 0.1, 0.7 })
        {
            var url = $"https://example.com/{run.Pages.Count}";
            run.Pages.Add(new() { Url = url, Indexable = true, IndexablePageRank = score });
            source.Pages.Add(new() { Url = url, Impressions = 1 });
        }
        GscInsights.Apply(run, source, new() { LowImpressionThreshold = 10 }, new(new Uri("https://example.com/")), []);
        Assert.Equal("https://example.com/5", Assert.Single(run.Issues).Url);
        run.Pages.ForEach(page => page.IndexablePageRank = 0);
        GscInsights.Apply(run, source, new() { LowImpressionThreshold = 10 }, new(new Uri("https://example.com/")), []);
        Assert.Empty(run.Issues);
    }
}
