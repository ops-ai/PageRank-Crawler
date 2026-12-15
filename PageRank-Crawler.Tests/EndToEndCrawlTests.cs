using System.Net;
using System.Text;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class EndToEndCrawlTests
{
    [Fact(Timeout = 180000)]
    public async Task Crawls_a_fixture_site_the_way_googlebot_would()
    {
        await using var site = new FixtureSite();
        var runner = new CrawlRunner(new CrawlConfig
        {
            Concurrency = 2,
            MaxPages = 50,
            MaxDepth = 4,
            MaxPerPattern = 50,
            NavigationTimeoutMs = 15000,
            TakeScreenshots = false,
            CrawlTrapThreshold = 25
        }, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        var crawl = await runner.RunAsync(site.BaseUri, Path.Combine(Path.GetTempPath(), "pagerank-e2e-" + Guid.NewGuid().ToString("N")), CancellationToken.None);
        var snapshot = new CrawlAnalyzer(new CrawlConfig()).Analyze(crawl, ["fixture topic"]);

        var secret = snapshot.Pages.Single(page => page.Url.EndsWith("/secret", StringComparison.Ordinal));
        Assert.False(secret.RobotsAllowed);
        Assert.Equal(0, secret.StatusCode);

        Assert.Equal("noindex", snapshot.Pages.Single(page => page.Url.EndsWith("/noindex")).IndexableReason);
        Assert.Equal("canonicalized", snapshot.Pages.Single(page => page.Url.EndsWith("/canonical-page")).IndexableReason);
        Assert.True(snapshot.Pages.Single(page => page.Url.EndsWith("/target")).Indexable);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "redirect-chain" && issue.Url.EndsWith("/old"));
        Assert.Contains(snapshot.Issues, issue => issue.Code == "orphan-page" && issue.Url.EndsWith("/orphan"));
        Assert.Contains(snapshot.Issues, issue => issue.Code == "rendered-only-links" && issue.Url.EndsWith("/js-page"));
        Assert.Contains(snapshot.Suggestions, suggestion => suggestion.Keyword == "fixture topic" && suggestion.ToUrl.EndsWith("/target"));
        Assert.Contains(snapshot.Duplicates, duplicate => duplicate.Distance <= 3);

        var store = snapshot.Pages.Single(page => page.Url.EndsWith("/store/", StringComparison.Ordinal));
        Assert.Equal(200, store.StatusCode);
        Assert.True(store.Indexable);
        Assert.Equal(store.WordCount, store.RawWordCount);
        Assert.True(store.RawWordCount > 10);
        Assert.Equal("", store.Error);
        var slashless = snapshot.Pages.Single(page => page.Url.EndsWith("/store", StringComparison.Ordinal));
        Assert.Equal(308, slashless.StatusCode);
        Assert.Equal(store.Url, slashless.IndexableTarget);
        Assert.DoesNotContain(snapshot.Issues, issue => issue.Code == "rendered-only-content" && issue.Url.Contains("/store", StringComparison.Ordinal));
    }

    private sealed class FixtureSite : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly string _words = string.Join(' ', Enumerable.Repeat("community reading group details for local visitors who stop by often", 6));

        public FixtureSite()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            BaseUri = new Uri($"http://127.0.0.1:{port}/");
            _listener.Prefixes.Add(BaseUri.AbsoluteUri);
            _listener.Start();
            _ = Task.Run(ListenAsync);
        }

        public Uri BaseUri { get; }

        public ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            return ValueTask.CompletedTask;
        }

        private async Task ListenAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception)
                {
                    break;
                }

                _ = Task.Run(() => Handle(context));
            }
        }

        private void Handle(HttpListenerContext context)
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var response = context.Response;
            try
            {
                switch (path)
                {
                    case "/robots.txt":
                        Text(response, $"User-agent: *\nDisallow: /secret\n\nSitemap: {BaseUri}sitemap.xml\n", "text/plain");
                        return;
                    case "/sitemap.xml":
                        Text(response, $"""
                            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                              <url><loc>{BaseUri}target</loc></url>
                              <url><loc>{BaseUri}orphan</loc></url>
                            </urlset>
                            """, "application/xml");
                        return;
                    case "/old":
                        Redirect(response, $"{BaseUri}mid");
                        return;
                    case "/mid":
                        Redirect(response, $"{BaseUri}target");
                        return;
                    case "/target":
                        Html(response, Page("fixture topic", "fixture topic", "<p>The best fixture topic in town.</p>"));
                        return;
                    case "/canonical-page":
                        Html(response, Page("Canonical page", "Canonical page", "<p>Duplicate.</p>", $"<link rel=\"canonical\" href=\"{BaseUri}target\">"));
                        return;
                    case "/noindex":
                        Html(response, Page("Hidden", "Hidden", "<p>Hidden.</p>", "<meta name=\"robots\" content=\"noindex\">"));
                        return;
                    case "/secret":
                        Html(response, Page("Secret", "Secret", "<p>Secret.</p>"));
                        return;
                    case "/js-page":
                        Html(response, """
                            <html><head><title>JS page</title></head><body>
                            <h1>JS page</h1>
                            <a href="/about">About</a>
                            <script>document.body.insertAdjacentHTML('beforeend','<a href="/js-only">Rendered</a>');</script>
                            </body></html>
                            """);
                        return;
                    case "/js-only":
                        Html(response, Page("JS only", "JS only", "<p>Rendered target.</p>"));
                        return;
                    case "/dup-a":
                    case "/dup-b":
                        Html(response, Page(path, path, $"<p>{_words}</p>"));
                        return;
                    case "/about":
                        Html(response, Page("About", "About", "<p>Read about our fixture topic and another fixture topic.</p>"));
                        return;
                    case "/orphan":
                        Html(response, Page("Orphan", "Orphan", "<p>Nobody links here.</p>"));
                        return;
                    case "/store":
                        Redirect(response, $"{BaseUri}store/", 308);
                        return;
                    case "/store/":
                        Html(response, Page("Store", "Store", "<p>This store page is only served at the address that ends in a slash, and the other form redirects to it.</p>"));
                        return;
                    default:
                        Html(response, Page("Home", "Home", """
                            <p>Welcome.</p>
                            <nav>
                              <a href="/old">Old</a>
                              <a href="/canonical-page">Canonical</a>
                              <a href="/noindex">Hidden</a>
                              <a href="/secret">Secret</a>
                              <a href="/js-page">JS</a>
                              <a href="/dup-a">Dup A</a>
                              <a href="/dup-b">Dup B</a>
                              <a href="/about">About</a>
                              <a href="/store">Store</a>
                            </nav>
                            """));
                        return;
                }
            }
            catch (Exception)
            {
                response.Abort();
            }
        }

        private static string Page(string title, string h1, string body, string head = "")
            => $"<html><head><title>{title}</title>{head}</head><body><h1>{h1}</h1>{body}</body></html>";

        private static void Html(HttpListenerResponse response, string html) => Text(response, html, "text/html; charset=utf-8");

        private static void Text(HttpListenerResponse response, string text, string contentType)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            response.StatusCode = 200;
            response.ContentType = contentType;
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
            response.Close();
        }

        private static void Redirect(HttpListenerResponse response, string location, int status = 301)
        {
            response.StatusCode = status;
            response.Headers["Location"] = location;
            response.ContentLength64 = 0;
            response.Close();
        }
    }
}
