using System.Net;
using PuppeteerSharp;

namespace PageRank_Crawler.Crawling;

/// <summary>
/// Chrome adds cookies after request interception. A Secure HttpOnly CF_Authorization
/// cookie can reach another HTTPS port even when the original Access headers cannot.
/// Use an isolated, cookie-blocking profile only for protected crawls.
/// </summary>
internal sealed class ProtectedBrowserProfile : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pagerank-access-");

    internal string UserDataDir => _directory.FullName;

    internal ProtectedBrowserProfile()
    {
        try
        {
            var profile = _directory.CreateSubdirectory("Default");
            // Chromium CONTENT_SETTING_BLOCK. Applies to both network and script cookies.
            File.WriteAllText(Path.Combine(profile.FullName, "Preferences"),
                """{"profile":{"default_content_setting_values":{"cookies":2}}}""");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Fail closed if a browser update or managed policy overrides our preference.
    // Use a disposable, intercepted document before adding any Access credentials.
    internal static async Task VerifyAsync(IBrowser browser, Uri origin)
    {
        await using var context = await browser.CreateBrowserContextAsync().ConfigureAwait(false);
        var page = await context.NewPageAsync().ConfigureAwait(false);
        await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
        page.AddRequestInterceptor(request => request.RespondAsync(new ResponseData
        {
            Status = HttpStatusCode.OK,
            ContentType = "text/html",
            Body = """<html><head><title>Cookie probe</title><link rel="icon" href="data:,"></head></html>"""
        }));
        await page.GoToAsync(origin.GetLeftPart(UriPartial.Authority) + "/").ConfigureAwait(false);
        if (await page.GetTitleAsync().ConfigureAwait(false) != "Cookie probe"
            || await page.EvaluateExpressionAsync<bool>("document.cookie = 'probe=1; Secure; Path=/'; document.cookie !== ''").ConfigureAwait(false)
            || (await context.GetCookiesAsync().ConfigureAwait(false)).Length != 0)
            throw new InvalidOperationException("Protected crawl stopped. Chrome must block cookies before Access credentials can be sent.");
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
