using System.Net;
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
}
