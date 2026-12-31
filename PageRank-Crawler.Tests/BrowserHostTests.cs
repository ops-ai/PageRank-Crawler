using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class BrowserHostTests
{
    [Fact(Timeout = 120000)]
    public async Task Restarts_Chrome_after_the_configured_number_of_renders()
    {
        var config = new CrawlConfig
        {
            ChromeRestartAfterPages = 2,
            ChromeRestartAfterHungRenders = 0
        };
        await using var host = await BrowserHost.StartAsync(
            config,
            NullLogger.Instance,
            userDataDir: null,
            accessOrigin: null,
            CancellationToken.None);

        Assert.Equal(1, host.Generation);
        await RenderOnce(host);
        Assert.Equal(1, host.Generation);
        await RenderOnce(host);
        Assert.Equal(1, host.Generation);
        await RenderOnce(host);
        Assert.Equal(2, host.Generation);
    }

    [Fact(Timeout = 180000)]
    public async Task Crawl_still_renders_pages_when_Chrome_restarts_during_the_run()
    {
        using var ports = new TcpListener(IPAddress.Loopback, 0);
        ports.Start();
        var site = new Uri($"http://127.0.0.1:{((IPEndPoint)ports.LocalEndpoint).Port}/");
        ports.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(site.AbsoluteUri);
        listener.Start();
        var serving = Task.Run(async () =>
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

                var path = ctx.Request.Url!.AbsolutePath;
                var html = path switch
                {
                    "/" => "<html><body><a href='/a'>A</a><a href='/b'>B</a><a href='/c'>C</a></body></html>",
                    _ => $"<html><body><h1>{path}</h1><a href='/'>Home</a></body></html>"
                };
                var bytes = System.Text.Encoding.UTF8.GetBytes(html);
                ctx.Response.ContentType = "text/html";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        try
        {
            var configuration = new CrawlConfig
            {
                Concurrency = 2,
                MaxPages = 4,
                MaxDepth = 2,
                MaxPerPattern = 4,
                NavigationTimeoutMs = 15000,
                TakeScreenshots = false,
                ChromeRestartAfterPages = 2,
                ChromeRestartAfterHungRenders = 0
            };
            var runner = new CrawlRunner(configuration, NullLogger.Instance);
            var crawl = await runner.RunAsync(
                site,
                Path.Combine(Path.GetTempPath(), "pagerank-chrome-restart-" + Guid.NewGuid().ToString("N")),
                CancellationToken.None);

            var rendered = crawl.Pages
                .Select(page => PageSpillStore.TryLoadPage(crawl.RunDirectory, page.Url) ?? page)
                .Count(page => page.Document?.Rendered != null);
            Assert.True(rendered >= 2);
            Assert.All(crawl.Pages, page => Assert.Null(page.Document));
        }
        finally
        {
            listener.Stop();
            await serving;
        }
    }

    private static async Task RenderOnce(BrowserHost host)
    {
        await using var lease = await host.AcquireAsync(CancellationToken.None);
        await using var context = await lease.Browser.CreateBrowserContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync("<html><body>ok</body></html>");
        await page.CloseAsync();
    }
}
