using System.Net;
using System.Text;
using OfficeOpenXml;
using PageRank_Crawler.Serp;

namespace PageRank_Crawler.Tests;

public sealed class SerpTests : IDisposable
{
    private const string Target = "https://owned.test/Case";
    private const string Key = "fixture-only-secret";
    private const string Location = "North,Ohio,United States";
    private readonly string _dir = Directory.CreateTempSubdirectory("organic-").FullName;
    private readonly Plan _plan = new(["coffee & tea"], [new(Location, Target, ["North"])]);
    private string Cache => Path.Combine(_dir, "organic-run.json");
    private ExcelPackage Open() => new(new FileInfo(Path.Combine(_dir, "organic.xlsx")));
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg, CancellationToken token)
        {
            Requests.Add(msg.RequestUri!);
            return Task.FromResult(respond(msg));
        }
    }

    private static HttpResponseMessage Body(string text, string mime = "text/html") =>
        new() { Content = new StringContent(text, Encoding.UTF8, mime) };
    private static HttpResponseMessage Redirect(string url) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) } };
    private static HttpResponseMessage Results(string rows = "") => Body($$"""
        {"search_metadata":{"status":"Success","processed_at":"2026-01-01 12:00:00 UTC"},
         "search_parameters":{"location_used":"North,Ohio,United States"},
         "local_results":[{"position":1,"link":"https://maps.test/"}],
         "ads":[{"position":1,"link":"https://ads.test/"}],
         "organic_results":[{{rows}}]}
        """, "application/json");

    private async Task<int> Collect(Plan plan, int budget, Fake api, Fake web, Func<string?>? key = null)
    {
        using var a = new HttpClient(api, false);
        using var w = new HttpClient(web, false);
        return await SerpCommand.Collect(plan, _dir, budget, a, new(w, TimeSpan.Zero), key ?? (() => Key), default);
    }

    [Fact]
    public async Task Forty_distinct_first_pages_only_after_preflight_and_no_repeat_spend()
    {
        var plan = new Plan(["one", "two", "three", "four", "five"],
            Enumerable.Range(1, 8).Select(i => new Market("Market " + i, Target, ["North"])).ToArray());
        var api = new Fake(_ => Results());
        var web = new Fake(_ => new(HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(plan, 39, api, web));
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(plan, 40, api, web, () => null));
        Assert.Empty(api.Requests);
        Assert.Empty(web.Requests);
        Assert.Equal(0, await Collect(plan, 40, api, web));
        Assert.Equal(0, await Collect(plan, 0, api, web, () => throw new Exception()));
        Assert.Equal(40, api.Requests.Count);
        Assert.Equal(40, api.Requests.Distinct().Count());
        Assert.All(api.Requests, u => Assert.StartsWith("https://serpapi.com/search.json?engine=google&device=mobile&gl=us&hl=en&start=0&", u.AbsoluteUri));
        Assert.Equal(2, web.Requests.Count);
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(_plan, 1, api, web));
        Assert.Throws<InvalidDataException>(() => (plan with { Keywords = ["same", "Same"] }).Validate());
        Assert.Throws<InvalidDataException>(() => (plan with { Keywords = [.. plan.Keywords, "six"] }).Validate());
    }

    [Fact]
    public async Task Workbook_distinguishes_repeated_gaps_wins_and_unseen_targets_and_replays_offline()
    {
        var plan = _plan with { Keywords = ["coffee & tea", "open now"] };
        var api = new Fake(msg => Results("""
            {"position":1,"link":"https://a.test/stores/1?utm_source=x","title":"=unsafe()"},
            {"position":2,"link":"https://yelp.com/dir"},
            {"position":3,"link":"https://b.test/stores/1"},
            {"position":8,"link":"https://owned.test/case"},
            {"position":5,"link":"https://c.test/stores/1"},
            {"position":6,"link":"https://d.test/stores/1"},
            {"position":7,"link":"https://e.test/blog/news"}
            """ + (msg.RequestUri!.Query.Contains("open%20now") ? "" : """
            ,{"position":4,"link":"https://owned.test/Case#store"}
            """)));
        var web = new Fake(msg =>
        {
            var u = msg.RequestUri!;
            if (msg.Headers.Authorization != null || u.ToString().Contains(Key)) throw new Exception();
            if (u.AbsolutePath == "/robots.txt") return new(HttpStatusCode.NotFound);
            return Body("""
                <p>Order your favorite drink here and pick it up inside this store today</p>
                <a href="/not-followed">Menu</a><img src="http://localhost/"><script src="/no"></script>
                <script type="application/ld+json">{"@type":"Store"}</script>
                """ + (u.Host switch
                {
                    "a.test" or "b.test" => "<title>North</title><h1>North</h1><p>Hours $10</p>",
                    "owned.test" => "<p>Get directions</p>",
                    _ => ""
                }));
        });
        Assert.Equal(0, await Collect(plan, 2, api, web));
        Assert.Contains("q=coffee%20%26%20tea", api.Requests[0].Query);
        Assert.Equal(10, web.Requests.Count);
        Assert.Equal(10, web.Requests.Distinct().Count());
        var before = File.ReadAllText(Cache);
        Assert.DoesNotContain(Key, before);
        Assert.DoesNotContain("maps.test", before);
        Assert.DoesNotContain("ads.test", before);
        var snapshot = Path.Combine(_dir, "snapshot.json");
        File.WriteAllText(snapshot, """
            {"crawledAt":"2025-01-02T00:00:00Z","pages":[{"url":"https://owned.test/Case","statusCode":200,
             "document":{"rendered":{}},"wordCount":35,"renderedOnlyLinks":2,"inboundLinks":7}]}
            """);
        Assert.Equal(0, await Program.Main(["serp", "replay", _dir, snapshot]));
        Assert.Equal(before, File.ReadAllText(Cache));
        using var report = Open();
        var sheets = report.Workbook.Worksheets;
        Assert.Equal("4", sheets["Searches"].Cells[2, 3].Text);
        Assert.Equal("Unseen", sheets["Searches"].Cells[3, 3].Text);
        Assert.Equal("Directory", sheets["Organic results"].Cells[3, 5].Text);
        Assert.True(string.IsNullOrEmpty(sheets["Organic results"].Cells[2, 7].Formula));
        var evidence = sheets["Page evidence"];
        Assert.Equal("1", evidence.Cells[2, 16].Text);
        Assert.Contains("35 rendered", evidence.Cells[2, 17].Text);
        Assert.Equal("7", evidence.Cells[2, 18].Text);
        var review = sheets["Review"];
        var findings = Enumerable.Range(2, review.Dimension.End.Row - 1)
            .Select(i => (review.Cells[i, 2].Text, review.Cells[i, 3].Text, review.Cells[i, 4].Text)).ToArray();
        Assert.Contains(("coffee & tea", "Repeated gap", "Hours cue"), findings);
        Assert.Contains(("coffee & tea", "Target advantage", "Directions cue"), findings);
        Assert.Contains(("open now", "Benchmark only", "Price cue"), findings);
        Assert.DoesNotContain(findings, x => x.Item1 == "open now" && x.Item2 == "Repeated gap");
    }

    [Theory]
    [InlineData("http://127.1/")]
    [InlineData("http://[::1]/")]
    [InlineData("https://user:pass@host.test/")]
    [InlineData("https://a.test/path?secret=1")]
    [InlineData("https://a.test:444/")]
    [InlineData("file:///etc/hosts")]
    public void Rejects_unsafe_targets(string url) => Assert.Null(PublicWeb.Clean(url));

    [Theory]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.3")]
    [InlineData("172.17.1.1")]
    [InlineData("100.100.100.200")]
    [InlineData("10.0.0.1")]
    public void Rejects_nonpublic_connections(string ip)
    {
        Assert.False(PublicWeb.Public(IPAddress.Parse(ip)));
        Assert.True(PublicWeb.Public(IPAddress.Parse("93.184.216.34")));
    }

    [Fact]
    public async Task Failed_search_stops_remaining_calls_never_logs_secret_or_retries()
    {
        var api = new Fake(msg => throw new HttpRequestException(msg.RequestUri!.AbsoluteUri));
        var web = new Fake(_ => throw new Exception());
        var plan = _plan with { Keywords = ["one", "two"] };
        Assert.Equal(2, await Collect(plan, 2, api, web));
        Assert.Single(api.Requests);
        Assert.DoesNotContain(Key, File.ReadAllText(Cache));
        Assert.Equal(2, await Collect(plan, 1, api, web));
        Assert.Contains("q=two", api.Requests[1].Query);
        Assert.Equal(2, await Collect(plan, 0, api, web));
        Assert.Equal(2, api.Requests.Count);
        Assert.Empty(web.Requests);
        using var report = Open();
        Assert.Equal("Unknown", report.Workbook.Worksheets["Searches"].Cells[2, 3].Text);
    }

    [Fact]
    public async Task Redirects_recheck_robots_and_reuse_final_URL_without_following_resources()
    {
        var web = new Fake(msg => msg.RequestUri!.AbsolutePath switch
        {
            "/robots.txt" => Body("User-agent: *\nDisallow: /x\nUser-agent: *\nDisallow: /%42locked", "text/plain"),
            "/first" => Redirect("/Blocked"),
            "/second" => Redirect("https://127.0.0.1/private"),
            "/third" => Redirect("/Case"),
            "/loop" => Redirect("/loop"),
            "/large" => Body(new string('a', 2_000_001)),
            _ => Body("<h1>Public</h1>")
        });
        using var http = new HttpClient(web);
        var fetcher = new LandingFetcher(http, TimeSpan.Zero);
        var run = new OrganicRun(_plan, 1);
        foreach (var path in new[] { "first", "second", "third", "Case", "loop", "large" })
            await fetcher.Fetch("https://owned.test/" + path, run, () => { }, default);
        Assert.Equal("Blocked by robots", run.Pages["https://owned.test/first"].Status);
        Assert.Contains("Unsafe", run.Pages["https://owned.test/second"].Status);
        Assert.Equal("Limited HTML", run.Pages[Target].Status);
        Assert.Equal("Redirect loop", run.Pages["https://owned.test/loop"].Status);
        Assert.Contains("size", run.Pages["https://owned.test/large"].Status);
        Assert.Equal(7, web.Requests.Count);
        Assert.DoesNotContain(web.Requests, u => u.AbsolutePath is "/Blocked" or "/private");
    }

    [Fact]
    public async Task Escaped_key_in_provider_fields_is_never_saved_or_forwarded()
    {
        var api = new Fake(_ => Results("""
            {"position":1,"link":"https://else.test/fixture-only-\u0073ecret","title":"fixture-only-\u0073ecret"}
            """));
        var web = new Fake(_ => new(HttpStatusCode.NotFound));
        Assert.Equal(2, await Collect(_plan, 1, api, web));
        Assert.DoesNotContain(Key, File.ReadAllText(Cache));
        Assert.Empty(web.Requests);
    }

    [Fact]
    public void Empty_rule_ends_agent_list_and_disallows_still_apply()
    {
        var policy = Crawling.RobotsPolicy.Parse("""
            User-agent: *
            Disallow:
            User-agent: OtherBot
            Allow: /
            User-agent: *
            Disallow: /
            """, "PageRankCrawler");
        Assert.False(policy.IsAllowed(new Uri(Target)));
    }

    [Fact]
    public void Configured_directories_are_excluded_and_targets_must_be_public_pages()
    {
        var plan = _plan with { Directories = ["www.directory.test"] };
        plan.Validate();
        Assert.Equal("Directory", Comparison.Excluded(plan, "https://directory.test/locations/1"));
        Assert.Throws<InvalidDataException>(() => (plan with { Directories = ["directory.test/path"] }).Validate());
        Assert.Throws<InvalidDataException>(() => (plan with
            { Locations = [new(Location, "https://owned.test/logout", ["North"])] }).Validate());
    }

    [Fact]
    public async Task Challenge_pages_and_unavailable_robots_cannot_supply_evidence()
    {
        var web = new Fake(msg => msg.RequestUri!.AbsolutePath == "/robots.txt"
            ? new(msg.RequestUri.Host == "owned.test" ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden)
            : Body("<title>Just a moment...</title>Checking your browser before accessing the site. Please verify you are human."));
        using var http = new HttpClient(web);
        var fetcher = new LandingFetcher(http, TimeSpan.Zero);
        var run = new OrganicRun(_plan, 1);
        await fetcher.Fetch(Target, run, () => { }, default);
        await fetcher.Fetch("https://other.test/", run, () => { }, default);
        Assert.Null(run.Pages[Target].Facts);
        Assert.Equal("Robots unavailable", run.Pages["https://other.test/"].Status);
        Assert.Equal(3, web.Requests.Count);
    }
}
