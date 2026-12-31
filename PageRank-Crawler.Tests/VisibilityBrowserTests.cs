using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Visibility;
using static PageRank_Crawler.Visibility.VisibilityReport;

namespace PageRank_Crawler.Tests;

public class VisibilityBrowserTests
{
    [Fact(Timeout = 180000)]
    public async Task Captures_device_locale_entity_player_alias_and_first_screen_evidence()
    {
        using var ports = new TcpListener(IPAddress.Loopback, 0);
        ports.Start();
        var site = new Uri($"http://127.0.0.1:{((IPEndPoint)ports.LocalEndpoint).Port}/");
        ports.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(site.AbsoluteUri);
        listener.Start();
        string Url(string path) => new Uri(site, path).AbsoluteUri;
        var hoursRequests = 0;
        var serve = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                var req = ctx.Request;
                var res = ctx.Response;
                string html = "";
                switch (req.Url!.AbsolutePath)
                {
                    case "/finder":
                        html =
                            req.Headers["Accept-Language"]?.StartsWith("fr") == true
                                ? "<a href='/store?tracking=fixture#hours'>Store</a>"
                                : "<a href='/Store#hours'>Other path case</a>";
                        break;
                    case "/store":
                        html = """
                        <div data-ad-slot="hero" style="height:900px">Advertisement</div><h1>10 Oak St</h1>
                        <p>Expired December promotion</p><details><summary>Services</summary>Hand wash</details>
                        <button onclick="fetch('/hours')">Show hours</button>
                        <script type="application/ld+json">{"@type":"AutoWash","@id":"#store","aggregateRating":{"@type":"AggregateRating","ratingValue":4.5},"openingHoursSpecification":{"@type":"OpeningHoursSpecification","dayOfWeek":"Monday","opens":"08:00","closes":"18:00"}}</script>
                        <iframe title="Player" src="/player"></iframe>
                        """;
                        if (req.UserAgent?.Contains("Mobile") != true)
                            html += "<p>Eight until six</p>";
                        break;
                    case "/hours":
                        Interlocked.Increment(ref hoursRequests);
                        break;
                    case "/alias":
                        res.Redirect(Url("parking"));
                        break;
                    case "/valid":
                        res.Redirect(Url("store"));
                        break;
                    case "/parking":
                        html =
                            "<div style='position:fixed;top:0'><ins data-ad-slot='a'>Ad</ins></div><p>This domain is for sale</p>";
                        break;
                    case "/player":
                        html = "<p>Player frame</p>";
                        break;
                    default:
                        res.StatusCode = 404;
                        break;
                }
                res.ContentType = "text/html";
                var b = Encoding.UTF8.GetBytes(
                    "<!doctype html><meta name='viewport' content='width=device-width'>" + html
                );
                try
                {
                    res.ContentLength64 = b.Length;
                    await res.OutputStream.WriteAsync(b);
                    res.Close();
                }
                catch (HttpListenerException)
                {
                    res.Abort();
                }
            }
        });
        var dir = Path.Combine(Path.GetTempPath(), "visibility-" + Guid.NewGuid().ToString("N"));
        try
        {
            var time = DateTimeOffset.Parse("2025-01-06T12:00:00Z");
            var store = new StoreInput
            {
                StoreId = "a",
                ProfileId = "gbp",
                Url = Url("store"),
                Address = "10 Oak St",
                HoursText = "Eight until six",
                Services = ["Hand wash"],
                TimeZone = "UTC",
                EntityId = Url("store#store"),
                ExpectsStars = true,
                ControlsReviews = true,
                Campaigns = [new("Expired December promotion", new(2024, 12, 31), "promotion")],
            };
            store.Hours.Weekly["Monday"] = "08:00-18:00";
            var profile = new ProfileInput
            {
                StoreId = "a",
                ProfileId = "gbp",
                At = time,
                Source = "profile snapshot",
                Hours = store.Hours,
            };
            var plan = new VisibilityInputs
            {
                Source = "fixture roster",
                ObservedAt = time,
                SearchAt = time,
                Stores = [store],
                Profiles = [profile],
                Finders = [new(Url("finder"), [new("a", "fr")])],
                Aliases = [new(Url("alias"), Url("store")), new(Url("valid"), Url("store"))],
                WatchPages = [new(Url("store"), Url("player"), null, null, null)],
            };
            var cfg = new CrawlConfig
            {
                Visibility = plan,
                IgnoredQueryParameters = ["tracking"],
                Concurrency = 1,
                MaxPages = 16,
                MaxDepth = 3,
                NavigationTimeoutMs = 10000,
                TakeScreenshots = true,
            };
            var crawl = await new CrawlRunner(cfg, NullLogger.Instance).RunAsync(
                new Uri(Url("valid")),
                dir,
                CancellationToken.None
            );
            var snapshot = new CrawlAnalyzer(cfg).Analyze(crawl, []);
            VisibilityAnalysis.Apply(snapshot, plan, dir);
            var rows = snapshot.Visibility!.Findings;
            Assert.Contains(
                rows,
                r =>
                    r.Check == 1
                    && r.Outcome == Context
                    && r.Evidence.Contains("rendered page 08:00-18:00")
            );
            Assert.Contains(rows, r => r.Check == 9 && r.Outcome == Discrepancy);
            Assert.Contains(
                rows,
                r =>
                    r.Check == 11
                    && r.Outcome == Discrepancy
                    && r.Evidence.Contains("desktop-only [Eight until six]")
                    && r.Evidence.Contains("Hand wash")
            );
            var finder = Assert.Single(rows, r => r.Check == 12);
            Assert.True(finder.Outcome == Discrepancy, finder.Evidence);
            Assert.Contains(rows, r => r.Check == 13 && r.Outcome == Discrepancy);
            Assert.Contains(
                rows,
                r => r.Check == 14 && r.Outcome == Context && r.Evidence.Contains("embedded frame")
            );
            Assert.Contains(
                rows,
                r => r.Check == 17 && r.Subject == Url("alias") && r.Outcome == Discrepancy
            );
            Assert.Contains(
                rows,
                r => r.Check == 17 && r.Subject == Url("valid") && r.Outcome == Context
            );
            var capture = snapshot
                .Pages.SelectMany(p => p.VisibilityRenders)
                .Single(r => r.RequestUrl == store.Url && r.Mode == "mobile");
            Assert.True(capture.ContentTop > capture.Height);
            Assert.True(File.Exists(Path.Combine(dir, capture.Screenshot!)));
            Assert.Contains(rows, r => r.Check == 18 && r.Evidence.Contains("div static"));
            var staticAd = Assert.Single(rows, r => r.Check == 18 && r.Subject == store.Url);
            Assert.DoesNotContain("overlay", staticAd.Evidence);
            Assert.Contains(
                rows,
                r =>
                    r.Check == 18
                    && r.Subject == Url("parking")
                    && r.Evidence.Contains("fixed")
                    && r.Evidence.Contains("maxOverlayFraction=")
            );
            plan.Profiles.Clear();
            store.Hours.Weekly["Monday"] = "closed";
            VisibilityAnalysis.Apply(snapshot, plan, dir);
            Assert.Contains(
                snapshot.Visibility!.Findings,
                r =>
                    r.Check == 1
                    && r.Outcome == Discrepancy
                    && r.Evidence.Contains("profile unknown")
                    && r.Evidence.Contains("rendered page 08:00-18:00")
            );
            Assert.Equal(0, hoursRequests);
        }
        finally
        {
            listener.Stop();
            await serve;
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }
}
