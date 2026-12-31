using System.Net;
using OfficeOpenXml;
using PageRank_Crawler.Reporting;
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
        var configuration = new CrawlConfig
        {
            Concurrency = 2,
            MaxPages = 50,
            MaxDepth = 4,
            MaxPerPattern = 50,
            NavigationTimeoutMs = 15000,
            TakeScreenshots = false,
            CompareDesktopNavigation = true,
            CaptureNodeCreationStacks = true,
            CaptureAssetMetadata = true,
            CaptureRuntimeMessages = true,
            UserAgent = CrawlConfig.DefaultUserAgent.Replace(
                "Chrome/131.0.6778.139",
                "Chrome/1.0.0.123"
            ),
            CrawlTrapThreshold = 25,
        };
        var runner = new CrawlRunner(configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        var crawl = await runner.RunAsync(site.BaseUri, Path.Combine(Path.GetTempPath(), "pagerank-e2e-" + Guid.NewGuid().ToString("N")), CancellationToken.None);
        var snapshot = new CrawlAnalyzer(configuration).Analyze(crawl, ["fixture topic"]);
        Assert.All(crawl.Pages, page => Assert.Null(page.Document));
        Assert.All(snapshot.Pages, page => Assert.Null(page.Document));
        RunSnapshotStore.Hydrate(snapshot, crawl.RunDirectory);

        var root = snapshot.Pages.Single(p => p.Url == site.BaseUri.AbsoluteUri);
        Assert.False(root.LinkExtractionLimitReached);
        var capped = snapshot.Pages.Single(p => p.Url.EndsWith("/js-only"));
        Assert.True(capped.LinkExtractionLimitReached);
        Assert.Equal(0, capped.OutboundLinks);
        Assert.NotNull(root.Document?.Rendered);
        Assert.NotNull(root.Document?.Raw);
        var phaseTwo = root.Document.Rendered.Study;
        var actualEngine = Assert
            .Single(phaseTwo,r => r.Kind == "render" && r.Values.ContainsKey("engine"))
            .Values["engine"];
        Assert.Contains("Chrome/", actualEngine);
        Assert.DoesNotContain("1.0.0.123", actualEngine);
        Assert.Contains(
            root.Study,
            r => r.Kind == "browser" && r.Values.GetValueOrDefault("engine") == actualEngine
        );
        Assert.Contains(
            phaseTwo,
            r =>
                r.Kind == "viewport"
                && r.Values.GetValueOrDefault("maxOverlayFraction") == "1"
                && r.Values.ContainsKey("overlayCapped")
        );
        Assert.Contains(phaseTwo, r => r.Kind == "style" && r.Values.ContainsKey("fontSize"));
        Assert.Contains(phaseTwo, r => r.Kind == "color" && r.Values.ContainsKey("alpha"));
        Assert.Contains(phaseTwo, r => r.Kind == "timing" && r.Values.ContainsKey("nodeIds"));
        Assert.Contains(phaseTwo, r => r.Kind == "image" && r.Values.ContainsKey("dHash"));
        Assert.Contains(
            root.Study,
            r => r.Kind == "alternate" && r.Source == "sitemap" && r.Values["language"] == "en-US"
        );
        var scriptPage = snapshot.Pages.Single(p => p.Url.EndsWith("/js-page"));
        Assert.Contains(
            scriptPage.Document!.Rendered!.Study,
            r =>
                r.Kind == "node"
                && r.Values.GetValueOrDefault("creationScript")?.EndsWith("/js-page") == true
        );
        Assert.Contains(
            scriptPage.Document.Rendered.Study,
            r => r.Kind == "console" && r.Values.GetValueOrDefault("message") == "fixture console"
        );
        Assert.Contains(
            scriptPage.Study,
            r =>
                r.Kind == "offer"
                && r.Values.GetValueOrDefault("title") == "Rendered pass"
                && r.Source.StartsWith("rendered JSON-LD")
        );
        Assert.DoesNotContain(scriptPage.Document.Raw!.Study, r => r.Kind == "schema.Product");
        Assert.Contains(
            root.Study,
            r => r.Kind == "desktopViewport" && r.Values.ContainsKey("maxOverlayFraction")
        );
        Assert.True(
            root.Document.Rendered.Anchors.Any(a =>
                a.TextByteOffset.HasValue && a.TextByteLength > 0
            )
        );
        Assert.Contains(root.Diagnostics!.Fragments, f => f.Start == "fixture" && f.Matches > 0);
        Assert.Contains(root.Document.Rendered.ImageOccurrences, i => i.Alt == "Fixture sign" && i.Visible == true);
        Assert.Contains(root.Diagnostics.ImageDirectives, d => d.Name == "noindex" && d.SubjectUrl!.EndsWith("/sign.svg"));
        Assert.Equal("en", root.Document.Rendered.Language);
        foreach (var doc in new[] { root.Document.Raw!, root.Document.Rendered })
        {
            Assert.Contains(doc.Regions, r => r.Name == "role=navigation" && r.Value.Contains("Fixture landmark"));
            Assert.Contains(doc.Anchors, a => a.Href.EndsWith("/old") && a.SameHost == true);
        }
        var nested = Assert.Single(root.Document.BrowserResponses, r => r.Url.EndsWith("/frame-two"));
        Assert.False(nested.IsMainFrame);
        Assert.True(nested.FrameCommitted);
        Assert.NotNull(nested.FrameId);
        Assert.NotNull(nested.LoaderId);
        Assert.Contains(root.Diagnostics.ResourcePolicies, p => p.Target == nested.Url && p.Framing == "allow direct parent");
        Assert.DoesNotContain(root.Diagnostics.ResourcePolicies, p => p.Target == root.Url);
        Assert.NotNull(root.Http?.BodySha256);
        Assert.Contains(root.Diagnostics.Terms, t => t.Frequency > 0 && t.DocumentFrequency >= 1 && t.Idf >= 1);
        Assert.Contains(root.Diagnostics.IndexableEdges, e => e.Share > 0 && e.Share <= 1);
        Assert.True(snapshot.Pages.Single(p => p.Url.EndsWith("/js-page")).Document!.NewRenderedTokens > 0);
        var old = snapshot.Pages.Single(p => p.Url.EndsWith("/old"));
        Assert.Equal(new Uri(site.BaseUri, "old").AbsoluteUri, old.Navigation?.Desktop);
        Assert.Equal(new Uri(site.BaseUri, "target").AbsoluteUri, old.Navigation?.Mobile);
        Assert.Equal(2, old.Diagnostics!.Measures["distinctDesktopUrlsAtMobileDestination"]);
        var metrics = snapshot.Pages.SelectMany(p => p.Diagnostics!.Measures.Keys).ToHashSet();
        var required = PageRank_Crawler.Reporting.MappingCatalog.Rows.SelectMany(r => r.SnapshotEvidence.Split(" | "))
            .Where(path => path.StartsWith("Pages.Diagnostics.Measures.")).Select(path => path.Split('.')[^1]).ToHashSet();
        Assert.Equal(["minDomainHomeOutdegree", "sameDomainIncomingOccurrences"], required.Except(metrics).Order(StringComparer.Ordinal)); // The fixture host is an IP address.

        var secret = snapshot.Pages.Single(page => page.Url.EndsWith("/secret", StringComparison.Ordinal));
        Assert.False(secret.RobotsAllowed);
        Assert.Null(secret.Http);
        Assert.Null(secret.Document);
        Assert.DoesNotContain("bodyTokens", secret.Diagnostics!.Measures.Keys);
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
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.xlsx");
            ExcelReport.Write(snapshot, path);
            using var workbook = new ExcelPackage(new FileInfo(path));
            var sheets = workbook.Workbook.Worksheets;
            Assert.Equal(snapshot.Issues.Count, sheets["Issue Detail"].Tables[0].Address.End.Row - 1);
            Assert.Equal(snapshot.Links.Count, sheets["Link Detail"].Tables[0].Address.End.Row - 1);
            Assert.Contains(sheets["Affected Pages"].Cells, cell => cell.Text == "redirect-chain");
            Assert.Contains(sheets["Measurement Samples"].Cells, cell => cell.Text == actualEngine);
        }
        finally { folder.Delete(true); }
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
                              <url><loc>{BaseUri}</loc><x:link xmlns:x="http://www.w3.org/1999/xhtml" rel="alternate" hreflang="en-US" href="{BaseUri}target"/></url>
                              <url><loc>{BaseUri}target</loc></url>
                              <url><loc>{BaseUri}orphan</loc></url>
                            </urlset>
                            """, "application/xml");
                        return;
                    case "/frame-one":
                        Html(response, "<iframe src='/frame-two'></iframe>");
                        return;
                    case "/frame-two":
                        response.Headers["X-Frame-Options"] = "SAMEORIGIN";
                        Html(response, "<p>Nested frame.</p>");
                        return;
                    case "/sign.svg":
                        response.Headers["X-Robots-Tag"] = "googlebot-image: noindex";
                        Text(
                            response,
                            "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='red'/></svg>",
                            "image/svg+xml"
                        );
                        return;
                    case "/other-old":
                        if (context.Request.UserAgent?.Contains("Mobile") == true) Redirect(response, $"{BaseUri}target");
                        else Html(response, Page("Desktop landing", "Desktop landing", ""));
                        return;
                    case "/old":
                        if (context.Request.UserAgent?.Contains("Mobile") == false)
                        {
                            Html(response, Page("Desktop old", "Desktop old", ""));
                            return;
                        }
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
                            <script>
                              document.body.insertAdjacentHTML('beforeend','<a href="/js-only">Rendered</a>');
                              const marker=document.createElement('p'); marker.textContent='Created by this script'; document.body.append(marker);
                              console.log('fixture console');
                              const ld=document.createElement('script');ld.type='application/ld+json';
                              ld.textContent=JSON.stringify({'@type':'Product',name:'Rendered pass'});document.head.append(ld);
                            </script>
                            </body></html>
                            """);
                        return;
                    case "/js-only":
                        Html(response, Page("JS only", "JS only", """
                            <p>Rendered target.</p>
                            <script>
                              document.body.insertAdjacentHTML('beforeend',
                                '<a href="mailto:a@example.test"></a>'.repeat(2000) + '<a href="/beyond-limit">Lost</a>');
                            </script>
                            """));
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
                        Html(
                            response,
                            Page(
                                "Home",
                                "Home",
                                """
                                <p>Welcome.</p><div style="position:fixed;inset:0;pointer-events:none"></div>
                                <div role="navigation">Fixture landmark</div><iframe src="/frame-one"></iframe>
                                <img width="10" height="10" src="/sign.svg" alt="Fixture sign">
                                <a href="/other-old">Other redirect</a><a href="/target#:~:text=fixture">Fixture fragment</a>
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
                                """
                            )
                        );
                        return;
                }
            }
            catch (Exception)
            {
                response.Abort();
            }
        }

        private static string Page(string title, string h1, string body, string head = "")
            => $"<html lang=\"en\"><head><title>{title}</title><meta name=\"description\" content=\"A fixture description for our pages.\"><meta property=\"article:published_time\" content=\"2025-01-23\">{head}</head><body><h1>{h1}</h1>{body}</body></html>";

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
