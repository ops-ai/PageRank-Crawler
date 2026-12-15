using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PuppeteerSharp;

namespace PageRank_Crawler.Crawling;

public sealed class RawFetch
{
    public int StatusCode { get; set; }

    public string FinalUrl { get; set; } = "";

    public string Body { get; set; } = "";

    public string ContentType { get; set; } = "";

    public string XRobotsTag { get; set; } = "";

    public List<RedirectHop> Hops { get; set; } = [];

    public string Error { get; set; } = "";

    public bool RobotsBlocked { get; set; }
}

public sealed class PageFetcher
{
    private readonly HttpClient _http;
    private readonly IBrowser? _browser;
    private readonly CrawlConfig _config;
    private readonly UrlNormalizer _normalizer;
    private readonly IRobotsPolicy _robots;
    private readonly ILogger _logger;
    private readonly string? _screenshotDirectory;

    public PageFetcher(HttpClient http, IBrowser? browser, CrawlConfig config, UrlNormalizer normalizer, ILogger logger, string? screenshotDirectory, IRobotsPolicy robots)
    {
        _http = http;
        _browser = browser;
        _config = config;
        _normalizer = normalizer;
        _robots = robots;
        _logger = logger;
        _screenshotDirectory = screenshotDirectory;
    }

    /// <summary>Raw fetch only, for tests that do not launch a browser.</summary>
    internal PageFetcher(HttpClient http, CrawlConfig config, UrlNormalizer normalizer, ILogger logger, IRobotsPolicy robots)
        : this(http, null, config, normalizer, logger, null, robots)
    {
    }

    public async Task<IReadOnlyList<PageSnapshot>> FetchAsync(string url, int depth, CancellationToken cancellationToken)
    {
        var rawTask = FetchRawAsync(url, cancellationToken);
        var renderedTask = _browser == null
            ? Task.FromResult(new RenderedFetch { FinalUrl = url })
            : RenderAsync(url, cancellationToken);
        await Task.WhenAll(rawTask, renderedTask).ConfigureAwait(false);
        var raw = await rawTask.ConfigureAwait(false);
        var rendered = await renderedTask.ConfigureAwait(false);

        var finalUrl = FirstNonEmpty(raw.FinalUrl, rendered.FinalUrl, url);
        var blocked = raw.RobotsBlocked || rendered.RobotsBlocked || !DestinationAllowed(finalUrl);
        var status = blocked ? 0 : raw.StatusCode != 0 ? raw.StatusCode : rendered.StatusCode;
        var snapshots = new List<PageSnapshot>();
        foreach (var hop in raw.Hops)
        {
            if (hop.From == finalUrl)
                continue;

            snapshots.Add(new PageSnapshot
            {
                Url = hop.From,
                FinalUrl = finalUrl,
                StatusCode = hop.StatusCode,
                Depth = depth,
                RobotsAllowed = true,
                Redirects = hop.From == url ? raw.Hops : []
            });
        }

        var page = new PageSnapshot
        {
            Url = finalUrl,
            FinalUrl = finalUrl,
            StatusCode = status,
            Depth = depth,
            RobotsAllowed = !blocked,
            XRobotsTag = blocked ? "" : raw.XRobotsTag,
            Error = blocked ? "Blocked by robots.txt" : JoinErrors(raw.Error, rendered.Error),
            LayoutDuration = rendered.LayoutDuration,
            ScriptDuration = rendered.ScriptDuration,
            TaskDuration = rendered.TaskDuration,
            JsHeapUsedSize = rendered.JsHeapUsedSize,
            JsHeapTotalSize = rendered.JsHeapTotalSize,
            Nodes = rendered.Nodes,
            JsEventListeners = rendered.JsEventListeners
        };

        if (blocked)
        {
            snapshots.Add(page);
            return snapshots;
        }

        ExtractedPage? rawExtract = null;
        if (raw.Body.Length > 0 && (raw.ContentType.Contains("html", StringComparison.OrdinalIgnoreCase) || raw.ContentType.Length == 0))
        {
            var basis = Uri.TryCreate(finalUrl, UriKind.Absolute, out var parsed) ? parsed : _normalizer.Site;
            rawExtract = PageExtractor.FromHtml(raw.Body, basis);
            page.RawTitle = rawExtract.Title;
            page.RawCanonical = NormalizeOrEmpty(rawExtract.Canonical, basis);
            page.RawMetaRobots = rawExtract.MetaRobots;
            page.RawWordCount = PageExtractor.CountWords(rawExtract.VisibleText);
        }

        if (rendered.Extracted != null && status is >= 200 and < 300)
        {
            var basis = Uri.TryCreate(finalUrl, UriKind.Absolute, out var parsed) ? parsed : _normalizer.Site;
            var extracted = rendered.Extracted;
            page.Title = extracted.Title;
            page.MetaDescription = extracted.MetaDescription;
            page.MetaRobots = extracted.MetaRobots;
            page.H1 = extracted.H1;
            page.Headings = extracted.Headings;
            page.Canonical = NormalizeOrEmpty(extracted.Canonical, basis);
            page.VisibleText = extracted.VisibleText;
            page.WordCount = PageExtractor.CountWords(extracted.VisibleText);
            page.JsonLdTypes = extracted.JsonLdTypes;
            page.ImgAlts = extracted.ImgAlts;
            var pageNofollow = PageExtractor.HasDirective(page.MetaRobots, "nofollow") || PageExtractor.HasDirective(page.XRobotsTag, "nofollow");
            page.Links = PageExtractor.AggregateLinks(finalUrl, extracted, rawExtract, pageNofollow, _normalizer);
            if (rawExtract != null)
            {
                page.TitleDiffers = !Same(page.RawTitle, page.Title);
                page.CanonicalDiffers = !Same(page.RawCanonical, page.Canonical);
                page.MetaRobotsDiffers = !Same(page.RawMetaRobots, page.MetaRobots);
                var renderedOnly = page.Links.Where(link => !link.InRawHtml).Select(link => link.To).Distinct().ToList();
                page.RenderedOnlyLinks = renderedOnly.Count;
                page.RenderedOnlyLinkSample = string.Join(" ", renderedOnly.Take(20));
            }
        }
        else if (rawExtract != null && status is >= 200 and < 300)
        {
            page.Title = rawExtract.Title;
            page.MetaDescription = rawExtract.MetaDescription;
            page.MetaRobots = rawExtract.MetaRobots;
            page.H1 = rawExtract.H1;
            page.Headings = rawExtract.Headings;
            page.Canonical = page.RawCanonical;
            page.VisibleText = rawExtract.VisibleText;
            page.WordCount = page.RawWordCount;
            page.JsonLdTypes = rawExtract.JsonLdTypes;
            page.ImgAlts = rawExtract.ImgAlts;
            var pageNofollow = PageExtractor.HasDirective(page.MetaRobots, "nofollow") || PageExtractor.HasDirective(page.XRobotsTag, "nofollow");
            page.Links = PageExtractor.AggregateLinks(finalUrl, rawExtract, rawExtract, pageNofollow, _normalizer);
        }

        snapshots.Add(page);
        return snapshots;
    }

    internal async Task<RawFetch> FetchRawAsync(string url, CancellationToken cancellationToken)
    {
        var result = new RawFetch { FinalUrl = url };
        var current = url;
        try
        {
            for (var hop = 0; hop < 10; hop++)
            {
                if (!DestinationAllowed(current))
                {
                    result.RobotsBlocked = true;
                    result.FinalUrl = current;
                    result.StatusCode = 0;
                    result.Error = "Blocked by robots.txt";
                    return result;
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.TryAddWithoutValidation("User-Agent", _config.UserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400 && response.Headers.Location != null)
                {
                    var next = _normalizer.Normalize(response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location.AbsoluteUri
                        : new Uri(new Uri(current), response.Headers.Location).AbsoluteUri);
                    if (next == null)
                        break;

                    result.Hops.Add(new RedirectHop { From = current, To = next, StatusCode = status });
                    current = next;
                    continue;
                }

                result.StatusCode = status;
                result.FinalUrl = current;
                result.XRobotsTag = response.Headers.TryGetValues("X-Robots-Tag", out var tags) ? string.Join(", ", tags) : "";
                result.ContentType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (status is >= 200 and < 300)
                    result.Body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                return result;
            }

            result.Error = "Redirect chain exceeded 10 hops";
            result.FinalUrl = current;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            result.FinalUrl = current;
            return result;
        }
    }

    private async Task<RenderedFetch> RenderAsync(string url, CancellationToken cancellationToken)
    {
        var rendered = new RenderedFetch { FinalUrl = url };
        IBrowserContext? context = null;
        try
        {
            var browser = _browser ?? throw new InvalidOperationException("No browser is available for a rendered fetch.");
            context = await browser.CreateBrowserContextAsync().ConfigureAwait(false);
            var page = await context.NewPageAsync().ConfigureAwait(false);
            await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
            page.Request += async (_, requestEvent) =>
            {
                var request = requestEvent.Request;
                try
                {
                    if (request.ResourceType == ResourceType.Document && !DestinationAllowed(request.Url))
                    {
                        rendered.RobotsBlocked = true;
                        rendered.FinalUrl = _normalizer.Normalize(request.Url) ?? request.Url;
                        await request.AbortAsync().ConfigureAwait(false);
                        return;
                    }

                    await request.ContinueAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not continue a browser request to {Url}", request.Url);
                }
            };
            await page.SetUserAgentAsync(_config.UserAgent).ConfigureAwait(false);
            await page.SetViewportAsync(new ViewPortOptions
            {
                Width = _config.ViewportWidth,
                Height = _config.ViewportHeight,
                IsMobile = true,
                HasTouch = true,
                DeviceScaleFactor = 2
            }).ConfigureAwait(false);

            IResponse? response = null;
            try
            {
                response = await page.GoToAsync(url, new NavigationOptions
                {
                    Timeout = _config.NavigationTimeoutMs,
                    WaitUntil = [WaitUntilNavigation.Networkidle2]
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                rendered.Error = ex.Message;
                _logger.LogWarning("Rendered navigation to {Url} did not settle: {Message}", url, ex.Message);
            }

            if (response != null)
            {
                rendered.StatusCode = (int)response.Status;
                rendered.FinalUrl = _normalizer.Normalize(page.Url) ?? page.Url;
            }

            try
            {
                var json = await page.EvaluateFunctionAsync<string>(PageExtractor.BrowserScript).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                    rendered.Extracted = PageExtractor.FromJson(json);
            }
            catch (Exception ex)
            {
                rendered.Error = JoinErrors(rendered.Error, ex.Message);
            }

            try
            {
                var metrics = await page.MetricsAsync().ConfigureAwait(false);
                rendered.LayoutDuration = Metric(metrics, "LayoutDuration");
                rendered.ScriptDuration = Metric(metrics, "ScriptDuration");
                rendered.TaskDuration = Metric(metrics, "TaskDuration");
                rendered.JsHeapUsedSize = (long)Metric(metrics, "JSHeapUsedSize");
                rendered.JsHeapTotalSize = (long)Metric(metrics, "JSHeapTotalSize");
                rendered.Nodes = (long)Metric(metrics, "Nodes");
                rendered.JsEventListeners = (long)Metric(metrics, "JSEventListeners");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Metrics unavailable for {Url}", url);
            }

            if (_screenshotDirectory != null && rendered.Extracted != null)
            {
                try
                {
                    Directory.CreateDirectory(_screenshotDirectory);
                    await page.ScreenshotAsync(ScreenshotFile(_screenshotDirectory, url)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Screenshot failed for {Url}", url);
                }
            }
        }
        catch (Exception ex)
        {
            rendered.Error = JoinErrors(rendered.Error, ex.Message);
            _logger.LogWarning(ex, "Rendered fetch failed for {Url}", url);
        }
        finally
        {
            if (context != null)
            {
                try { await context.CloseAsync().ConfigureAwait(false); }
                catch (Exception ex) { _logger.LogDebug(ex, "Could not close browser context"); }
            }
        }

        return rendered;
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var buffer = new char[16 * 1024];
        var builder = new StringBuilder();
        while (builder.Length < 2_000_000)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, 2_000_000 - builder.Length)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }

    private static double Metric(IDictionary<string, decimal> metrics, string name)
        => metrics.TryGetValue(name, out var value) ? (double)value : 0;

    private static string ScreenshotFile(string directory, string url)
    {
        var slug = Regex.Replace(url, "[^a-zA-Z0-9]+", "_").Trim('_');
        if (slug.Length > 80)
            slug = slug[..80];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..8];
        return Path.Combine(directory, $"{slug}_{hash}.png");
    }

    private bool DestinationAllowed(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme is not ("http" or "https"))
            return true;

        return _robots.IsAllowed(uri);
    }

    private string NormalizeOrEmpty(string href, Uri basis) => _normalizer.Normalize(href, basis) ?? "";

    private static bool Same(string left, string right)
        => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string FirstNonEmpty(params string[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static string JoinErrors(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left)) return right;
        if (string.IsNullOrWhiteSpace(right)) return left;
        return left + " | " + right;
    }

    private sealed class RenderedFetch
    {
        public int StatusCode { get; set; }

        public string FinalUrl { get; set; } = "";

        public ExtractedPage? Extracted { get; set; }

        public string Error { get; set; } = "";

        public bool RobotsBlocked { get; set; }

        public double LayoutDuration { get; set; }

        public double ScriptDuration { get; set; }

        public double TaskDuration { get; set; }

        public long JsHeapUsedSize { get; set; }

        public long JsHeapTotalSize { get; set; }

        public long Nodes { get; set; }

        public long JsEventListeners { get; set; }
    }
}
