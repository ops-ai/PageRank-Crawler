using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PageRank_Crawler.Crawling;
using PuppeteerSharp;

namespace PageRank_Crawler.Tests;

public class ProtectedBrowserProfileTests
{
    [Fact(Timeout = 90000)]
    public async Task Access_profile_blocks_session_cookie_on_direct_and_redirected_requests_to_another_port()
    {
        // Chrome treats loopback as a trustworthy origin. Check what reached the
        // servers, since intercepted request headers omit browser-managed cookies.
        using var listener = new HttpListener();
        var origin = Listen(listener);
        listener.Start();
        var other = Listen(listener);
        var seen = new ConcurrentBag<(string Path, bool Cookie)>();
        var serving = ServeAsync();
        try
        {
            await VisitAsync(null);
            Assert.Contains(("/direct", true), seen);
            Assert.Contains(("/redirected", true), seen);
            seen.Clear();
            using var profile = new ProtectedBrowserProfile();
            await VisitAsync(profile);
            Assert.Contains(("/direct", false), seen);
            Assert.Contains(("/redirected", false), seen);
            Assert.DoesNotContain(seen, entry => entry.Cookie);
        }
        finally
        {
            listener.Stop();
            await serving;
        }

        async Task VisitAsync(ProtectedBrowserProfile? profile)
        {
            await using var browser = await Puppeteer.LaunchAsync(new LaunchOptions
            {
                Headless = true,
                UserDataDir = profile?.UserDataDir,
                ExecutablePath = ChromeLocator.Find()
            });
            var probe = new Uri("https://stage.example.test/");
            if (profile != null)
                await ProtectedBrowserProfile.VerifyAsync(browser, probe);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedBrowserProfile.VerifyAsync(browser, probe));
            await using var context = await browser.CreateBrowserContextAsync();
            var page = await context.NewPageAsync();
            await page.GoToAsync(origin);
            if (profile != null)
                Assert.Empty(await context.GetCookiesAsync());
        }

        async Task ServeAsync()
        {
            while (listener.IsListening)
            {
                HttpListenerContext exchange;
                try { exchange = await listener.GetContextAsync(); }
                catch (HttpListenerException) when (!listener.IsListening) { return; }
                catch (ObjectDisposedException) { return; }
                var request = exchange.Request;
                var response = exchange.Response;
                var path = request.Url!.AbsolutePath;
                seen.Add((path, request.Cookies["CF_Authorization"]?.Value == "test-session"));
                if (path == "/")
                {
                    response.AddHeader("Set-Cookie", "CF_Authorization=test-session; Secure; HttpOnly; Path=/; SameSite=Lax");
                    response.ContentType = "text/html";
                    var bytes = Encoding.UTF8.GetBytes($"<img src='/jump'><img src='{other}direct'>");
                    response.ContentLength64 = bytes.Length;
                    await response.OutputStream.WriteAsync(bytes);
                }
                else if (path == "/jump")
                    response.Redirect(other + "redirected");
                else
                    response.StatusCode = 204;
                response.Close();
            }
        }
    }

    private static string Listen(HttpListener listener)
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
        socket.Stop();
        listener.Prefixes.Add(origin);
        return origin;
    }
}
