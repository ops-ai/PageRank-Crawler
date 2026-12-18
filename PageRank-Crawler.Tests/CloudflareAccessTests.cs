using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class CloudflareAccessTests
{
    private const string Origin = "https://stage.example.test";
    private const string Prefix = "PAGERANK_CF_ACCESS_";
    private const string Token = "test-application.jwt.signature";
    private const string Client = "test-client.access";
    private const string Secret = "test-client-secret";
    private static readonly Uri Start = new(Origin + "/start");

    private static CloudflareAccess? Read(string? scope, string? token, string? client = null, string? secret = null)
    {
        var env = new Dictionary<string, string?>
        {
            [Prefix + "ORIGIN"] = scope, [Prefix + "TOKEN"] = token,
            [Prefix + "CLIENT_ID"] = client, [Prefix + "CLIENT_SECRET"] = secret
        };
        var session = CloudflareAccess.Read(Start, key => env[key], key => env.Remove(key));
        Assert.All(env.Values, value => Assert.Null(value));
        return session;
    }

    [Fact]
    public void Anonymous_crawl_remains_the_default() => Assert.Null(Read(null, null));

    [Theory]
    [InlineData(null, Token, null, null)]
    [InlineData(Origin, null, null, null)]
    [InlineData(Origin, "", null, null)]
    [InlineData(Origin, Token, Client, Secret)]
    [InlineData(Origin, null, Client, null)]
    [InlineData(Origin, null, null, Secret)]
    [InlineData(Origin, null, Client, "bad\r\ninjected: value")]
    [InlineData(Origin, "bad\nvalue", null, null)]
    [InlineData("http://stage.example.test", Token, null, null)]
    [InlineData("https://other.example.test", Token, null, null)]
    [InlineData("https://user@stage.example.test", Token, null, null)]
    [InlineData(Origin + ":8000", Token, null, null)]
    [InlineData(Origin + "/path", Token, null, null)]
    [InlineData(Origin + "?input=true", Token, null, null)]
    public void Rejects_incomplete_conflicting_or_unscoped_configuration_without_echoing_values(
        string? scope, string? token, string? client, string? secret)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read(scope, token, client, secret));
        Assert.DoesNotContain(Token, error.Message);
        Assert.DoesNotContain(Secret, error.Message);
        Assert.DoesNotContain(Client, error.Message);
        Assert.DoesNotContain("bad", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Http_and_Chrome_add_the_same_credentials_only_on_exact_https_origin(bool service)
    {
        var access = service ? Read(Origin + "/", null, Client, Secret)! : Read(Origin + ":443", Token)!;
        Dictionary<string, string> original = new() { ["Accept-Language"] = "en-US" };
        var expected = service
            ? new Dictionary<string, string> { ["CF-Access-Client-Id"] = Client, ["CF-Access-Client-Secret"] = Secret }
            : new Dictionary<string, string> { ["Cf-Access-Token"] = Token };
        var chrome = access.BrowserOverrides("https://STAGE.example.test:443/script.js", original)!.Headers;
        Assert.Equal("en-US", chrome["Accept-Language"]);
        Assert.Single(original);
        foreach (var (name, value) in expected)
            Assert.Equal(value, chrome[name]);

        var calls = new List<Dictionary<string, string>>();
        using var http = new HttpClient(access.Wrap(new Stub(request =>
        {
            calls.Add(request.Headers.ToDictionary(h => h.Key, h => h.Value.Single()));
            return new HttpResponseMessage(HttpStatusCode.OK);
        })));
        using var allowed = new HttpRequestMessage(HttpMethod.Get, Start);
        using var response = await http.SendAsync(allowed);
        Assert.Empty(allowed.Headers);
        Assert.Equal(expected, Assert.Single(calls));
        calls.Clear();

        foreach (var other in new[] { "http://stage.example.test/", "https://stage.example.test.evil.test/",
                     "https://stage.example.test:8443/", "https://stage.example.test@external.test/",
                     "https://assets.stage.example.test/", "https://external.test/", "https://user@stage.example.test/" })
        {
            Assert.Null(access.BrowserOverrides(other, original));
            var stripped = access.BrowserOverrides(other, chrome)!.Headers;
            Assert.Equal("en-US", stripped["Accept-Language"]);
            Assert.Single(stripped);
            using var external = await http.GetAsync(other);
        }
        Assert.All(calls, headers => Assert.Empty(headers));
    }

    [Fact]
    public async Task Robots_sitemap_redirect_and_revalidation_are_scoped_and_evidence_omits_credentials()
    {
        var access = Read(Origin, Token)!;
        var calls = new List<(string Url, bool Authenticated)>();
        using var http = new HttpClient(access.Wrap(new Stub(request =>
        {
            var uri = request.RequestUri!;
            calls.Add((uri.AbsoluteUri, request.Headers.TryGetValues("Cf-Access-Token", out var h) && h.Single() == Token));
            if (uri.AbsolutePath == "/robots.txt")
                return Ok($"User-agent: *\nSitemap: {Origin}/map.xml");
            if (uri.AbsolutePath == "/map.xml")
                return Ok($"<urlset><url><loc>{Start}</loc></url></urlset>");
            if (uri.AbsolutePath == "/start")
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new("https://elsewhere.test/") } };
            if (uri.Host == "elsewhere.test")
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new(Origin + "/final") } };
            if (request.Headers.IfNoneMatch.Any())
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            var reply = Ok("<html><title>Test</title></html>");
            reply.Headers.ETag = new("\"v1\"");
            reply.Headers.Add("Set-Cookie", "CF_Authorization=" + Token);
            return reply;
        })));
        var logger = NullLogger.Instance;
        var robots = await RobotsPolicy.LoadAsync(http, Start, "Test", logger, default);
        var normalizer = new UrlNormalizer(Start);
        var urls = await SitemapReader.ReadAsync(http, robots.Sitemaps, normalizer, 10, "Test", logger, default);
        var fetcher = new PageFetcher(http, new CrawlConfig { RevalidateWithValidators = true }, normalizer, logger, robots);
        var raw = await fetcher.FetchRawAsync(Assert.Single(urls), default);
        Assert.Equal(200, raw.StatusCode);
        Assert.Equal(304, raw.Transactions.Last().ConditionalStatus);
        Assert.Equal([(Origin + "/robots.txt", true), (Origin + "/map.xml", true), (Start.AbsoluteUri, true),
            ("https://elsewhere.test/", false), (Origin + "/final", true), (Origin + "/final", true)], calls);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(raw));
    }

    [Theory]
    [InlineData(302, "https://team.cloudflareaccess.com/cdn-cgi/access/login/test?redirect_url=private")]
    [InlineData(302, "/cdn-cgi/access/login/test")]
    [InlineData(401, null)]
    [InlineData(403, null)]
    public async Task Access_denial_blocks_the_report_even_when_robots_recovers(int status, string? location)
    {
        var access = Read(Origin, Token)!;
        using var http = new HttpClient(access.Wrap(new Stub(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Headers = { Location = location == null ? null : new Uri(location, UriKind.RelativeOrAbsolute) }
        })));
        await RobotsPolicy.LoadAsync(http, Start, "Test", NullLogger.Instance, default);
        var error = Assert.Throws<InvalidOperationException>(access.ThrowIfDenied);
        Assert.DoesNotContain("private", error.Message);
        Assert.DoesNotContain(Token, error.Message);
        var chrome = Read(Origin, Token)!;
        Assert.False(chrome.BrowserRejected("https://elsewhere.test/", status, location));
        Assert.True(chrome.BrowserRejected(Origin, status, location));
        Assert.Throws<InvalidOperationException>(chrome.ThrowIfDenied);
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}
