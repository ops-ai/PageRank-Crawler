using System.Net;
using System.Text;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class RedirectSpillTests
{
    [Fact(Timeout = 180000)]
    public async Task Later_redirect_to_the_same_url_does_not_overwrite_the_accepted_sidecar()
    {
        await using var site = new RedirectSite();
        var runDirectory = Path.Combine(Path.GetTempPath(), "pagerank-redirect-spill-" + Guid.NewGuid().ToString("N"));
        var configuration = new CrawlConfig
        {
            Concurrency = 1,
            MaxPages = 10,
            MaxDepth = 3,
            MaxPerPattern = 10,
            NavigationTimeoutMs = 15000,
            TakeScreenshots = false,
            UserAgent = CrawlConfig.DefaultUserAgent.Replace(
                "Chrome/131.0.6778.139",
                "Chrome/1.0.0.123"
            ),
        };

        try
        {
            var crawl = await new CrawlRunner(configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
                .RunAsync(site.BaseUri, runDirectory, CancellationToken.None);

            var shared = Assert.Single(crawl.Pages, page => page.Url.EndsWith("/shared", StringComparison.Ordinal));
            Assert.Equal(200, shared.StatusCode);
            Assert.Contains("capture-", shared.Title, StringComparison.Ordinal);

            var sidecar = PageSpillStore.TryLoadPage(runDirectory, shared.Url);
            Assert.NotNull(sidecar);
            Assert.Equal(shared.StatusCode, sidecar.StatusCode);
            Assert.Equal(shared.Title, sidecar.Title);
            Assert.Equal(shared.VisibleText, sidecar.VisibleText);
            Assert.NotNull(sidecar.Document);
        }
        finally
        {
            if (Directory.Exists(runDirectory))
                Directory.Delete(runDirectory, recursive: true);
        }
    }

    private sealed class RedirectSite : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private int _sharedHits;

        public RedirectSite()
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
            var response = context.Response;
            try
            {
                var path = context.Request.Url?.AbsolutePath ?? "/";
                switch (path)
                {
                    case "/robots.txt":
                        Text(response, "User-agent: *\nAllow: /\n", "text/plain");
                        return;
                    case "/alias-one":
                    case "/alias-two":
                        response.StatusCode = 302;
                        response.Headers["Location"] = BaseUri + "shared";
                        response.ContentLength64 = 0;
                        response.Close();
                        return;
                    case "/shared":
                        var capture = Interlocked.Increment(ref _sharedHits);
                        Html(response, $"<html lang=\"en\"><head><title>capture-{capture}</title></head><body><h1>Shared</h1><p>capture-{capture} unique destination body for spill matching.</p></body></html>");
                        return;
                    default:
                        Html(response, """
                            <html lang="en"><head><title>Home</title></head><body>
                            <h1>Home</h1>
                            <a href="/alias-one">One</a>
                            <a href="/alias-two">Two</a>
                            </body></html>
                            """);
                        return;
                }
            }
            catch (Exception)
            {
                response.Abort();
            }
        }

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
    }
}
