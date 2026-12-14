using Microsoft.Extensions.Logging;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Gsc;

/// <summary>
/// Requests each URL that Search Console reports and the crawl never reached, so the report can say
/// whether it is a page nothing links to, a redirect, or an address that now returns an error.
/// </summary>
public static class UnreachedUrlChecker
{
    public static async Task CheckAsync(RunSnapshot snapshot, HttpClient http, string userAgent, ILogger logger, CancellationToken cancellationToken)
    {
        var pages = snapshot.Pages.Where(page => page.GscOnly).ToList();
        if (pages.Count == 0)
            return;

        logger.LogInformation("Checking {Count} URLs that Search Console reports and the crawl did not reach", pages.Count);
        await Parallel.ForEachAsync(pages, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (page, token) =>
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, page.Url);
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                page.StatusCode = (int)response.StatusCode;
                if (response.Headers.Location is { } location)
                    page.FinalUrl = new Uri(new Uri(page.Url), location).AbsoluteUri;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Could not check {Url}: {Message}", page.Url, ex.Message);
            }
        }).ConfigureAwait(false);

        var byUrl = pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        foreach (var issue in snapshot.Issues.Where(issue => issue.Code == "gsc-page-not-crawled"))
        {
            if (byUrl.TryGetValue(issue.Url, out var page))
                issue.Detail = GscInsights.DescribeUnreached(page);
        }
    }
}
