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
    public List<HttpObservation> Transactions { get; } = [];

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
    internal CloudflareAccess? Access { get; init; }
    private readonly HttpClient _http;
    private readonly BrowserHost? _browsers;
    private readonly CrawlConfig _config;
    private readonly UrlNormalizer _normalizer;
    private readonly IRobotsPolicy _robots;
    private readonly ILogger _logger;
    private readonly string? _screenshotDirectory;

    internal PageFetcher(HttpClient http, BrowserHost? browsers, CrawlConfig config, UrlNormalizer normalizer, ILogger logger, string? screenshotDirectory, IRobotsPolicy robots)
    {
        _http = http;
        _browsers = browsers;
        _config = config;
        _normalizer = normalizer;
        _robots = robots;
        _logger = logger;
        _screenshotDirectory = screenshotDirectory;
    }

    public PageFetcher(HttpClient http, IBrowser? browser, CrawlConfig config, UrlNormalizer normalizer, ILogger logger, string? screenshotDirectory, IRobotsPolicy robots)
        : this(http, browser == null ? null : BrowserHost.Attach(browser, config, logger), config, normalizer, logger, screenshotDirectory, robots)
    {
    }

    /// <summary>Raw fetch only, for tests that do not launch a browser.</summary>
    internal PageFetcher(HttpClient http, CrawlConfig config, UrlNormalizer normalizer, ILogger logger, IRobotsPolicy robots)
        : this(http, (BrowserHost?)null, config, normalizer, logger, null, robots)
    {
    }

    public async Task<IReadOnlyList<PageSnapshot>> FetchAsync(string url, int depth, CancellationToken cancellationToken)
    {
        var rawTask = FetchRawAsync(url, cancellationToken);
        var renderedTask = _browsers == null
            ? Task.FromResult(new RenderedFetch { FinalUrl = url })
            : RenderAsync(url, cancellationToken);
        await Task.WhenAll(rawTask, renderedTask).ConfigureAwait(false);
        var raw = await rawTask.ConfigureAwait(false);
        var rendered = await renderedTask.ConfigureAwait(false);

        var finalUrl = FirstNonEmpty(raw.FinalUrl, rendered.FinalUrl, url);
        if (rendered.StatusCode is < 200 or >= 300 || rendered.FinalUrl != finalUrl)
            rendered.Extracted = null;
        var blocked = raw.RobotsBlocked || rendered.RobotsBlocked || !DestinationAllowed(finalUrl);
        var status = blocked ? 0 : raw.StatusCode != 0 ? raw.StatusCode : rendered.StatusCode;
        var snapshots = new List<PageSnapshot>();
        foreach (var hop in raw.Hops)
        {
            if (hop.From == finalUrl)
                continue;

            snapshots.Add(new PageSnapshot
            {
                Http = raw.Transactions.FirstOrDefault(item => item.Url == hop.From),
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
            Http = raw.Transactions.LastOrDefault(item => item.Url == finalUrl),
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
            page.LinkExtractionLimitReached = extracted.LinkExtractionLimitReached;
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
            page.LinkExtractionLimitReached = rawExtract.LinkExtractionLimitReached;
            page.Links = PageExtractor.AggregateLinks(finalUrl, rawExtract, rawExtract, pageNofollow, _normalizer);
        }

        if (status is >= 200 and < 300 && (rawExtract != null || rendered.Extracted != null))
        {
            page.Document = new DocumentCapture
            {
                ImageRules = _robots is RobotsPolicy policy ?
                    (rendered.Extracted?.Evidence ?? rawExtract?.Evidence)?.ImageOccurrences
                        .Select(i => i.Url).Distinct().Select(policy.ImageRule).OfType<ResourceRule>().ToList() ?? [] : [],
                Raw = rawExtract?.Evidence,
                Rendered = rendered.Extracted?.Evidence,
                BrowserNavigations = rendered.Navigations,
                BrowserResponses = rendered.Responses.ToList(),
                BrowserUrl = rendered.StatusCode > 0 ? rendered.FinalUrl : null,
                BrowserRemoteAddress = rendered.RemoteAddress,
                BrowserResponsesCapped = rendered.ResponsesCapped,
                BrowserCertificateChainSha256 = rendered.CertificateChain,
                BrowserSctLogIds = rendered.SctLogs,
                BrowserTlsProtocol = rendered.TlsProtocol
            };
            var fingerprint = Evidence.EvidenceRecord.At(
                "fingerprint",
                page.Url,
                "TextTokens and SimHash v1"
            );
            var profile =
                _config.UserAgent
                + " "
                + _config.ViewportWidth
                + "x"
                + _config.ViewportHeight
                + (rendered.Extracted != null ? " rendered" : " raw");
            fingerprint.Put(
                "comparison",
                Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(profile)
                    )
                )
            );
            fingerprint.Put(
                "complete",
                page.Http?.TextTruncated != true
                    && (rawExtract?.VisibleText.Length ?? 0) < 200000
                    && (rendered.Extracted?.VisibleText.Length ?? 0) < 200000
            );
            if (rawExtract != null)
                fingerprint.Put(
                    "raw",
                    Analysis
                        .SimHash.Compute(Analysis.TextTokens.Tokenize(rawExtract.VisibleText))
                        .ToString("X16")
                );
            if (rendered.Extracted != null)
                fingerprint.Put(
                    "rendered",
                    Analysis
                        .SimHash.Compute(
                            Analysis.TextTokens.Tokenize(rendered.Extracted.VisibleText)
                        )
                        .ToString("X16")
                );
            var words = Analysis.TextTokens.Tokenize(page.VisibleText);
            for (int i = 0; i < Math.Min(8, words.Count - 2); i++)
                fingerprint.Put("shingle." + i, string.Join(" ", words.Skip(i).Take(3)));
            page.Study.Add(fingerprint);
            if (
                _config.CaptureAssetMetadata
                && Uri.TryCreate(finalUrl, UriKind.Absolute, out var assetBase)
            )
                await Evidence.AssetCollector.CollectAsync(
                    _http,
                    _robots,
                    assetBase,
                    page.Document,
                    _config.UserAgent,
                    cancellationToken
                );
            if (
                rawExtract != null
                && rendered.Extracted != null
                && rendered.Error.Length == 0
                && string.Equals(raw.FinalUrl, rendered.FinalUrl, StringComparison.Ordinal)
            )
            {
                var original = Analysis.TextTokens.Tokenize(rawExtract.VisibleText).CountBy(word => word).ToDictionary();
                var after = Analysis.TextTokens.Tokenize(rendered.Extracted.VisibleText);
                var added = after.CountBy(word => word).Sum(pair => Math.Max(0, pair.Value - original.GetValueOrDefault(pair.Key)));
                page.Document.TokenComparisonPartial = page.Http?.TextTruncated == true || rawExtract.VisibleText.Length >= 200000 || rendered.Extracted.VisibleText.Length >= 200000;
                page.Document.NewRenderedTokens = added;
                page.Document.NewRenderedTokenFraction = after.Count > 0 ? (double)added / after.Count : null;
            }
        }
        var requestPage = snapshots.FirstOrDefault(s => s.Url == url) ?? page;
        if (rendered.Visibility != null)
            requestPage.VisibilityRenders.Add(rendered.Visibility);
        snapshots.Add(page);
        if (_browsers != null && url == snapshots.First().Url && rendered.StatusCode > 0)
        {
            var desktop = _config.CompareDesktopNavigation || _config.Visibility.Stores.Any(s => s.Url == url)
                ? await RenderAsync(url, cancellationToken, desktop: true).ConfigureAwait(false)
                : null;
            if (desktop?.Visibility != null)
                requestPage.VisibilityRenders.Add(desktop.Visibility);
            var finder = _config.Visibility.Finders.FirstOrDefault(f => f.Url == url);
            if (finder != null)
            {
                foreach (var language in finder.Variants.Select(v => v.Language).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var variant = await RenderAsync(url, cancellationToken, locale: language);
                    if (variant.Visibility != null)
                        requestPage.VisibilityRenders.Add(variant.Visibility);
                }
            }
            if (desktop?.DesktopViewport is { } desktopViewport)
                snapshots.First().Study.Add(desktopViewport);
            snapshots.First().Navigation = new(
                url,
                rendered.FinalUrl,
                desktop is { StatusCode: > 0, RobotsBlocked: false } ? desktop.FinalUrl : null
            );
        }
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
                var decision = (_robots as RobotsPolicy)?.Explain(new Uri(current));
                var observation = new HttpObservation
                {
                    AllowedByRobots = decision?.Allowed,
                    RobotsSource = decision?.SourceUrl,
                    RobotsRetrievedAt = decision?.RetrievedAt,
                    Url = current,
                    StartedAt = DateTimeOffset.UtcNow,
                    RequestHeaders = HttpCapture.Headers(_http.DefaultRequestHeaders, request.Headers)
                };
                request.Options.Set(HttpCapture.ObservationKey, observation);
                result.Transactions.Add(observation);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                observation.ElapsedMs = clock.Elapsed.TotalMilliseconds;
                observation.Status = status;
                if (request.Headers.IfModifiedSince.HasValue || request.Headers.IfNoneMatch.Count > 0)
                {
                    observation.ConditionalStatus = status;
                    observation.ConditionalNotModified = status == 304 ? true : null;
                }
                observation.ReceivedHeaders = true;
                observation.Version = response.Version.ToString();
                observation.DeclaredBytes = response.Content.Headers.ContentLength;
                observation.MediaType = response.Content.Headers.ContentType?.MediaType;
                observation.Charset = response.Content.Headers.ContentType?.CharSet;
                observation.RangeStart = response.Content.Headers.ContentRange?.From;
                observation.RangeEnd = response.Content.Headers.ContentRange?.To;
                observation.RangeTotal = response.Content.Headers.ContentRange?.Length;
                observation.RawLocation = response.Headers.Location is { } location ? EvidencePrivacy.StripUserInfo(location.OriginalString) : null;
                observation.AuthenticationScheme = response.Headers.WwwAuthenticate.FirstOrDefault()?.Scheme;
                observation.ResponseHeaders = HttpCapture.Headers(response.Headers, response.Content.Headers);
                if (observation.ResponseHeaders.TryGetValue("Refresh", out var refresh) &&
                    double.TryParse(refresh.FirstOrDefault()?.Split(';')[0], System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                    observation.RefreshDelaySeconds = seconds;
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
                    result.Body = await HttpCapture.ReadBodyAsync(response.Content, observation, cancellationToken).ConfigureAwait(false);
                observation.ElapsedMs = clock.Elapsed.TotalMilliseconds;
                if (_config.RevalidateWithValidators && status == 200 && (response.Headers.ETag != null || response.Content.Headers.LastModified.HasValue))
                    await RevalidateAsync(request, response, observation, cancellationToken).ConfigureAwait(false);
                return result;
            }

            result.Error = "Redirect chain exceeded 10 hops";
            result.FinalUrl = current;
            return result;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (result.Transactions.LastOrDefault() is { } observation)
            {
                observation.Error = ex.GetType().Name;
                if (ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
                {
                    observation.TransportError = ex.InnerException?.Message ?? ex.Message;
                    if (observation.TransportError.Contains("certificate", StringComparison.OrdinalIgnoreCase))
                        observation.TlsValidationError = observation.TransportError;
                }
            }
            result.Error = ex.Message;
            result.FinalUrl = current;
            return result;
        }
    }

    private async Task RevalidateAsync(HttpRequestMessage original, HttpResponseMessage response, HttpObservation observation, CancellationToken token)
    {
        using var check = new HttpRequestMessage(HttpMethod.Get, original.RequestUri);
        check.Headers.TryAddWithoutValidation("User-Agent", _config.UserAgent);
        if (original.Headers.TryGetValues("Accept", out var accept)) check.Headers.TryAddWithoutValidation("Accept", accept);
        if (response.Headers.ETag is { } etag)
        {
            check.Headers.IfNoneMatch.Add(etag);
            observation.ConditionalValidator = "If-None-Match";
        }
        else
        {
            check.Headers.IfModifiedSince = response.Content.Headers.LastModified;
            observation.ConditionalValidator = "If-Modified-Since";
        }
        try
        {
            using var reply = await _http.SendAsync(check, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            observation.ConditionalStatus = (int)reply.StatusCode;
            if (reply.StatusCode == HttpStatusCode.NotModified) observation.ConditionalNotModified = true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Conditional request unavailable for {Url}", original.RequestUri);
        }
    }

    private async Task<RenderedFetch> RenderAsync(string url, CancellationToken cancellationToken, bool desktop = false, string? locale = null)
    {
        var rendered = new RenderedFetch { FinalUrl = url };
        IBrowserContext? context = null;
        BrowserLease? lease = null;
        try
        {
            var browsers = _browsers ?? throw new InvalidOperationException("No browser is available for a rendered fetch.");
            lease = await browsers.AcquireAsync(cancellationToken).ConfigureAwait(false);
            var browser = lease.Browser;
            context = await browser.CreateBrowserContextAsync().ConfigureAwait(false);
            var page = await context.NewPageAsync().ConfigureAwait(false);
            var tls = new BrowserTlsEvidence();
            var frames = new BrowserFrameEvidence();
            var events = new Evidence.BrowserEvents(_config.CaptureRuntimeMessages);
            var renderClock = System.Diagnostics.Stopwatch.StartNew();
            if (!desktop)
            {
                page.Popup += (_, args) => events.Opened(args.PopupPage.Url);
                if (_config.CaptureNodeCreationStacks)
                    await Evidence.NodeCreation.EnableAsync(page.Client);
                if (_config.CaptureNetworkIdentity)
                    page.Client.MessageReceived += tls.OnMessage;
                page.Client.MessageReceived += (_, args) =>
                {
                    events.Observe(args.MessageID, args.MessageData);
                    frames.Observe(args.MessageID, args.MessageData);
                    if (args.MessageID != "Page.frameScheduledNavigation" || !args.MessageData.TryGetProperty("reason", out var reason) ||
                        !args.MessageData.TryGetProperty("url", out var target)) return;
                    lock (rendered.Navigations)
                        if (rendered.Navigations.Count < DocumentCollector.Limit)
                            rendered.Navigations.Add(new(DocumentCollector.Short(reason.GetString()), DocumentCollector.Short(target.GetString())));
                };
            }
            await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
            page.Request += async (_, requestEvent) =>
            {
                var request = requestEvent.Request;
                try
                {
                    if (request.ResourceType == ResourceType.Document && !DestinationAllowed(request.Url))
                    {
                        if (request.Frame == page.MainFrame)
                        {
                            rendered.RobotsBlocked = true;
                            rendered.FinalUrl = _normalizer.Normalize(request.Url) ?? request.Url;
                        }
                        await request.AbortAsync().ConfigureAwait(false);
                        return;
                    }

                    await request.ContinueAsync(Access?.BrowserOverrides(request.Url, request.Headers)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (Access == null)
                        _logger.LogDebug(ex, "Could not continue a browser request to {Url}", request.Url);
                    else
                        _logger.LogDebug("Could not continue protected browser request ({ErrorType})", ex.GetType().Name);
                }
            };
            page.Response += (_, args) =>
            {
                var reply = args.Response;
                if (Access != null && Access.BrowserRejected(reply.Url, (int)reply.Status, reply.Headers.TryGetValue("location", out var destination) ? destination : null))
                    return;
                if (reply.Request.ResourceType is not (ResourceType.Document or ResourceType.Image or ResourceType.Media)) return;
                string? Header(string key) => reply.Headers.TryGetValue(key, out var value) ? DocumentCollector.Short(value) : null;
                lock (rendered.Responses)
                {
                    if (rendered.Responses.Count >= DocumentCollector.Limit) rendered.ResponsesCapped = true;
                    if (rendered.Responses.Count < DocumentCollector.Limit)
                    {
                        var frame = reply.Frame;
                        var parentUrl = frame?.ParentFrame?.Url;
                        var parentOrigin = Uri.TryCreate(parentUrl, UriKind.Absolute, out var parent) && parent.Scheme is "http" or "https"
                            ? EvidencePrivacy.StripUserInfo(parent.GetLeftPart(UriPartial.Authority)) : null;
                        rendered.Responses.Add(new(DocumentCollector.Short(reply.Url), reply.Request.Method.ToString(), reply.Request.ResourceType.ToString(), (int)reply.Status,
                            Header("location"), Header("content-type"), Header("x-robots-tag"), Header("x-frame-options"),
                            HttpCapture.FrameAncestors(Header("content-security-policy")), long.TryParse(Header("content-length"), out var bytes) ? bytes : null)
                        {
                            RequestId = reply.Request.Id, FrameId = frame?.Id, IsMainFrame = frame == null ? null : frame.Id == page.MainFrame.Id,
                            ParentOrigin = parentOrigin
                        });
                    }
                }
            };
            if (_config.Visibility.Finders.Any(f => f.Url == url))
                await context.OverridePermissionsAsync(new Uri(url).GetLeftPart(UriPartial.Authority),[]);
            if (locale != null)
                await page.SetExtraHttpHeadersAsync(new Dictionary<string, string> { ["Accept-Language"] = locale });
            await page.SetUserAgentAsync(desktop ? _config.DesktopUserAgent : _config.UserAgent).ConfigureAwait(false);
            await page.SetViewportAsync(new ViewPortOptions
            {
                Width = desktop ? 1280 : _config.ViewportWidth,
                Height = desktop ? 800 : _config.ViewportHeight,
                IsMobile = !desktop,
                HasTouch = !desktop,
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
                Access?.ThrowIfDenied();
                rendered.Error = ex.Message;
                _logger.LogWarning("Rendered navigation to {Url} did not settle: {Message}", url, ex.Message);
            }

            Access?.ThrowIfDenied();
            if (response != null)
            {
                rendered.StatusCode = (int)response.Status;
                rendered.RemoteAddress = _config.CaptureNetworkIdentity ? response.RemoteAddress?.IP : null;
                rendered.TlsProtocol = response.SecurityDetails?.Protocol;
                if (_config.CaptureNetworkIdentity && !desktop && response.SecurityDetails != null && Uri.TryCreate(response.Url, UriKind.Absolute, out var origin))
                {
                    rendered.SctLogs = tls.Logs(response.Url);
                    try { rendered.CertificateChain = await BrowserTlsEvidence.ChainAsync(page, origin).ConfigureAwait(false); }
                    catch (Exception ex) { _logger.LogDebug(ex, "Chrome certificate-chain metadata unavailable for {Host}", origin.Host); }
                }
                rendered.FinalUrl = _normalizer.Normalize(page.Url) ?? page.Url;
            }

            if (rendered.StatusCode is >= 200 and < 300 && !rendered.RobotsBlocked &&
                (!desktop || _config.Visibility.Stores.Any(s => s.Url == url)))
            {
                var language = response?.Request.Headers.FirstOrDefault(pair =>
                    pair.Key.Equals("Accept-Language", StringComparison.OrdinalIgnoreCase)).Value;
                var mode = desktop ? "desktop" : locale == null ? "mobile" : "locale:" + locale;
                try
                {
                    rendered.Visibility = await Visibility.BrowserProbe.Capture(
                        page, _config.Visibility, _normalizer, url, mode, rendered.StatusCode, language);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    _logger.LogDebug(ex, "Visibility observations unavailable for {Url}", url);
                }
            }
            if (locale != null)
                return rendered;
            if (desktop)
            {
                if (rendered.StatusCode is >= 200 and < 300)
                {
                    var json = await page.EvaluateFunctionAsync<string>(
                        "() => {const w=innerWidth,h=innerHeight;const fractions=Array.from(document.querySelectorAll('body *')).slice(0,256).filter(e=>['fixed','sticky'].includes(getComputedStyle(e).position) && e.checkVisibility({visibilityProperty:true,opacityProperty:true})).map(e=>{const b=e.getBoundingClientRect();return Math.max(0,Math.min(w,b.right)-Math.max(0,b.left))*Math.max(0,Math.min(h,b.bottom)-Math.max(0,b.top))/(w*h)});return JSON.stringify({width:w,height:h,maxOverlayFraction:Math.max(0,...fractions)});}"
                    );
                    var vp = Evidence.EvidenceRecord.At(
                        "desktopViewport",
                        rendered.FinalUrl,
                        "desktop CSS px; first 256 elements"
                    );
                    foreach (
                        var pair in System.Text.Json.JsonSerializer.Deserialize<
                            Dictionary<string, double>
                        >(json)!
                    )
                        vp.Put(pair.Key, pair.Value);
                    rendered.DesktopViewport = vp;
                }
                return rendered;
            }
            lock (rendered.Responses)
            {
                for (var i = 0; i < rendered.Responses.Count; i++)
                    rendered.Responses[i] = frames.Resolve(rendered.Responses[i]);
            }
            try
            {
                var json = await page.EvaluateFunctionAsync<string>(
                        PageExtractor.BrowserScript,
                        _config.CaptureAssetMetadata
                    )
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                    rendered.Extracted = PageExtractor.FromJson(json);
                if (rendered.Extracted?.Evidence is { } document)
                {
                    foreach (var record in document.Study)
                    {
                        record.Subject = Evidence.EvidenceRecord.Clean(record.Subject);
                        foreach (var key in record.Values.Keys.ToArray())
                            record.Values[key] = Evidence.EvidenceRecord.Clean(record.Values[key]);
                    }
                    if (_config.CaptureNodeCreationStacks)
                        document.Study.AddRange(await Evidence.NodeCreation.ReadAsync(page.Client));
                    document.Study.AddRange(events.Snapshot());
                    var timing = Evidence.EvidenceRecord.At(
                        "render",
                        page.Url,
                        "mobile navigation to extraction"
                    );
                    timing.Put(
                        "observedAtUsec",
                        (DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10
                    );
                    try
                    {
                        timing.Put("engine", await browser.GetVersionAsync().ConfigureAwait(false));
                    }
                    catch (PuppeteerException ex)
                    {
                        _logger.LogDebug(ex, "Browser version unavailable");
                    }
                    timing.Put("wallMs", renderClock.Elapsed.TotalMilliseconds);
                    document.Study.Add(timing);
                    var scripts = await page.EvaluateFunctionAsync<string[]>(
                        "() => Array.from(document.querySelectorAll('script[type=\"application/ld+json\"]')).slice(0,8).map(s=>s.textContent.slice(0,65537))"
                    );
                    Evidence.PublisherMarkup.ReadScripts(
                        scripts,
                        new Uri(page.Url),
                        "rendered JSON-LD",
                        document.Study
                    );
                }
            }
            catch (Exception ex)
            {
                rendered.Error = JoinErrors(rendered.Error, ex.Message);
            }

            try
            {
                var metrics = await page.MetricsAsync().ConfigureAwait(false);
                rendered.LayoutDuration = Metric(metrics, "LayoutDuration");
                if (
                    metrics.ContainsKey("LayoutDuration") && rendered.Extracted?.Evidence is { } doc
                )
                {
                    var r = Evidence.EvidenceRecord.At(
                        "render",
                        page.Url,
                        "Chrome Performance.getMetrics"
                    );
                    r.Put("layoutMs", rendered.LayoutDuration * 1000);
                    doc.Study.Add(r);
                }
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
                    var path = ScreenshotFile(_screenshotDirectory, url);
                    await page.ScreenshotAsync(path).ConfigureAwait(false);
                    if (rendered.Visibility != null)
                        rendered.Visibility.Screenshot = Path.Combine("screens", Path.GetFileName(path));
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
            if (lease != null)
            {
                lease.Error = rendered.Error;
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }

        return rendered;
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
        public bool ResponsesCapped { get; set; }
        public List<NamedValue> Navigations { get; } = [];
        public List<BrowserTransaction> Responses { get; } = [];
        public string? RemoteAddress { get; set; }
        public string[]? CertificateChain { get; set; }
        public string[]? SctLogs { get; set; }
        public string? TlsProtocol { get; set; }

        public int StatusCode { get; set; }

        public string FinalUrl { get; set; } = "";

        public Evidence.EvidenceRecord? DesktopViewport { get; set; }
        public Visibility.VisibilityRender? Visibility { get; set; }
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
