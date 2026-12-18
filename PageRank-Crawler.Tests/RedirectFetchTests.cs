using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class RedirectFetchTests
{
    [Fact]
    public async Task A_trailing_slash_redirect_is_requested_once()
    {
        var handler = new ScriptedHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/directory")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("/directory/", UriKind.Relative);
                return redirect;
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK);
            ok.Content = new StringContent("<html><title>Directory</title></html>", Encoding.UTF8, "text/html");
            return ok;
        });
        var fetcher = Fetcher(handler, RobotsPolicy.AllowAll);

        var raw = await fetcher.FetchRawAsync("https://example.com/directory", CancellationToken.None);

        Assert.Equal(200, raw.StatusCode);
        Assert.Equal("https://example.com/directory/", raw.FinalUrl);
        Assert.Equal(
            ["https://example.com/directory", "https://example.com/directory/"],
            handler.Requested);
    }

    [Fact]
    public async Task A_redirect_to_a_blocked_path_is_not_fetched()
    {
        var handler = new ScriptedHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/open")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://example.com/secret");
                return redirect;
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK);
            ok.Content = new StringContent("<html><a href=\"/next\">Next</a></html>", Encoding.UTF8, "text/html");
            return ok;
        });
        var policy = RobotsPolicy.Parse("User-agent: *\nDisallow: /secret\n");
        var fetcher = Fetcher(handler, policy);

        var pages = await fetcher.FetchAsync("https://example.com/open", 0, CancellationToken.None);

        Assert.DoesNotContain(handler.Requested, url => url.Contains("/secret", StringComparison.Ordinal));
        var blocked = Assert.Single(pages, page => page.Url == "https://example.com/secret");
        Assert.False(blocked.RobotsAllowed);
        Assert.Empty(blocked.Links);
        Assert.Equal(0, blocked.StatusCode);
    }

    [Fact]
    public async Task Optional_revalidation_retains_the_original_body_and_actual_304()
    {
        var handler = new ScriptedHandler(request =>
        {
            if (request.Headers.IfNoneMatch.Any()) return new HttpResponseMessage(HttpStatusCode.NotModified);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<h1>Original</h1>", Encoding.UTF8, "text/html") };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return response;
        });
        using var http = new HttpClient(handler);
        var fetcher = new PageFetcher(http, new CrawlConfig { RevalidateWithValidators = true }, new UrlNormalizer(new Uri("https://example.com/")), NullLogger.Instance, RobotsPolicy.AllowAll);
        var raw = await fetcher.FetchRawAsync("https://example.com/", default);
        var observed = Assert.Single(raw.Transactions);
        Assert.Equal(200, raw.StatusCode);
        Assert.Contains("Original", raw.Body);
        Assert.Equal(304, observed.ConditionalStatus);
        Assert.True(observed.ConditionalNotModified);
    }

    private static PageFetcher Fetcher(ScriptedHandler handler, IRobotsPolicy policy)
    {
        var http = new HttpClient(handler);
        return new PageFetcher(http, new CrawlConfig(), new UrlNormalizer(new Uri("https://example.com/")), NullLogger.Instance, policy);
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(respond(request));
        }
    }
}
