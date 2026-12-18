using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Google.Apis.Http;
using Google.Apis.SearchConsole.v1;
using Google.Apis.Services;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public sealed class SearchConsoleRankingTests
{
    private const string Site = "https://example.com/";
    private static readonly GscConfig Config = new() { SiteUrl = Site, LookbackDays = 3 };
    private static readonly UrlNormalizer Normalizer = new(new Uri(Site), ["utm"]);

    [Fact]
    public async Task Compares_final_equal_windows_and_keeps_property_and_page_queries_separate()
    {
        var handler = new RankingsHandler();
        var import = await Import(handler);
        Assert.Equal(10, handler.Calls);
        Assert.Empty(import.QueryWarnings);
        Assert.Equal(handler.FinalDay.ToString("yyyy-MM-dd"), import.EndDate);
        Assert.Equal(handler.FinalDay.AddDays(-2).ToString("yyyy-MM-dd"), import.StartDate);
        Assert.Equal(handler.FinalDay.AddDays(-3).ToString("yyyy-MM-dd"), import.PreviousEndDate);
        Assert.Equal(handler.FinalDay.AddDays(-5).ToString("yyyy-MM-dd"), import.PreviousStartDate);
        Assert.Equal(30, import.TotalImpressions);
        Assert.Equal(3, import.TotalClicks);

        var snapshot = new RunSnapshot { Gsc = GscInsights.KeepCrawledHosts(import, Normalizer) };
        GscInsights.Apply(snapshot, import, Config, Normalizer, []);
        Assert.Equal(import.PreviousStartDate, snapshot.Gsc.PreviousStartDate);
        Assert.Equal(import.PreviousEndDate, snapshot.Gsc.PreviousEndDate);
        Assert.Equal(1, snapshot.Gsc.QueryRows);
        Assert.Equal("", Assert.Single(snapshot.PropertyQueries).Page);
        Assert.Equal(20, snapshot.PropertyQueries[0].Impressions);
        Assert.Equal(3.5, snapshot.PropertyQueries[0].Position);
        Assert.Equal(5.5, Assert.Single(snapshot.PreviousPropertyQueries).Position);
        Assert.Equal(Site + "Store", Assert.Single(snapshot.PreviousQueries).Page);
        Assert.Equal(6, snapshot.PreviousQueries[0].Position);
        var pair = Assert.Single(snapshot.Queries);
        Assert.Equal(Site + "Store", pair.Page);
        Assert.Equal("car wash", pair.Query);
        Assert.Equal(1, pair.Clicks);
        Assert.Equal(10, pair.Impressions);
        Assert.Equal(.1, pair.Ctr);
        Assert.Equal(4, pair.Position);

        var csv = new GscImport { Csv = new(), Queries = [new() { Query = "unpaired" }] };
        snapshot.Gsc = GscInsights.KeepCrawledHosts(csv, Normalizer);
        GscInsights.Apply(snapshot, csv, Config, Normalizer, []);
        Assert.Empty(snapshot.PropertyQueries);
        Assert.Empty(snapshot.PreviousPropertyQueries);
        Assert.Empty(snapshot.PreviousQueries);
        Assert.Empty(snapshot.Gsc.PreviousStartDate);
        Assert.Empty(Assert.Single(snapshot.Queries).Page);
    }

    [Fact]
    public async Task Pagination_failure_keeps_first_page_without_silently_filling_missing_metrics()
    {
        var import = await Import(new RankingsHandler { Partial = true });
        var summary = GscInsights.KeepCrawledHosts(import, Normalizer);
        Assert.Equal(25_000, import.PreviousPropertyQueries.Count);
        Assert.Contains(summary.QueryWarnings, w => w.Contains("HTTP 403") && w.Contains("25000 rows"));
        Assert.Contains(summary.QueryWarnings, w => w.Contains("page/query: skipped 1"));
        Assert.Contains(summary.QueryWarnings, w => w.Contains(" query: skipped 1"));
        Assert.Empty(import.PreviousQueries);
        Assert.Single(import.Queries);
        Assert.Single(import.PropertyQueries);
    }

    [Theory]
    [InlineData(1, 20, false)]
    [InlineData(1.1, 20, true)]
    [InlineData(4, 20, true)]
    [InlineData(20, 20, true)]
    [InlineData(20.1, 20, false)]
    [InlineData(4, 19, false)]
    public void Striking_distance_includes_every_position_above_one_through_twenty(double position, double impressions, bool expected)
    {
        var snapshot = new RunSnapshot();
        var import = new GscImport { Queries = [new() { Query = "wash", Position = position, Impressions = impressions }] };
        GscInsights.Apply(snapshot, import, Config, Normalizer, []);
        Assert.Equal(expected, snapshot.Issues.Any(i => i.Code == "striking-distance"));
    }

    private static async Task<GscImport> Import(RankingsHandler handler)
    {
        using var service = new SearchConsoleService(new BaseClientService.Initializer
        {
            GZipEnabled = false, HttpClientFactory = new FixtureFactory(handler), ApplicationName = "ranking-fixture"
        });
        return await new SearchConsoleImporter(Config, NullLogger.Instance).ImportFromServiceAsync(service, [], default);
    }

    private sealed class FixtureFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class RankingsHandler : HttpMessageHandler
    {
        internal bool Partial { get; init; }
        internal int Calls { get; private set; }
        internal DateOnly FinalDay { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            var dimensions = string.Join("/", root.GetProperty("dimensions").EnumerateArray().Select(d => d.GetString()));
            Assert.Equal("final", root.GetProperty("dataState").GetString());
            Assert.Equal(dimensions.Contains("page") ? "byPage" : "byProperty", root.GetProperty("aggregationType").GetString());
            var end = DateOnly.ParseExact(root.GetProperty("endDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (dimensions == "date")
            {
                FinalDay = end.AddDays(-2);
                return Json(new { rows = Enumerable.Range(0, 6).Select(i => new
                {
                    keys = new[] { FinalDay.AddDays(-i).ToString("yyyy-MM-dd") }, clicks = 1, impressions = 10
                }) });
            }
            if (!dimensions.Contains("query")) return Json(new { });
            Assert.Equal("web", root.GetProperty("type").GetString());
            Assert.Equal(end.AddDays(-2).ToString("yyyy-MM-dd"), root.GetProperty("startDate").GetString());
            var prior = end == FinalDay.AddDays(-3);
            Assert.True(prior || end == FinalDay);
            if (Partial && prior)
            {
                if (dimensions == "page/query")
                    return Json(new { rows = new[] { new { keys = new[] { Site, "wash" }, clicks = 0, impressions = 20, ctr = 0 } } });
                if (root.GetProperty("startRow").GetInt32() == 0)
                    return Json(new { rows = Enumerable.Range(0, 25_000).Select(i => new
                    {
                        keys = new[] { $"wash {i}" }, clicks = 0, impressions = 20, ctr = 0, position = 5
                    }) });
                Assert.Equal(25_000, root.GetProperty("startRow").GetInt32());
                return Json(new { error = new { code = 403, message = "Forbidden" } }, HttpStatusCode.Forbidden);
            }
            if (dimensions == "query")
            {
                var row = new { keys = new[] { "car wash" }, clicks = 2, impressions = 20, ctr = .1, position = prior ? 5.5 : 3.5 };
                return Json(new { rows = Enumerable.Repeat(row, Partial ? 2 : 1) });
            }
            Assert.Equal("page/query", dimensions);
            return Json(new { rows = new[] { Site + "Store?utm=wash", "https://outside.example.com/" }.Select(url => new
            {
                keys = new[] { url, "car wash" }, clicks = 1, impressions = 10, ctr = .1, position = prior ? 6 : 4
            }) });
        }

        private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
}
