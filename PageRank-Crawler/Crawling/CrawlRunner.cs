using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

public sealed class CrawlRunner
{
    private readonly CrawlConfig _config;
    private readonly ILogger _logger;

    public CrawlRunner(CrawlConfig config, ILogger logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task<CrawlResult> RunAsync(Uri start, string runDirectory, CancellationToken cancellationToken)
    {
        var access = CloudflareAccess.FromEnvironment(start);
        var normalizer = new UrlNormalizer(start, _config.IgnoredQueryParameters, _config.HostAliases);
        var startUrl = normalizer.Normalize(start.AbsoluteUri) ?? start.AbsoluteUri;
        var include = Compile(_config.IncludePatterns);
        var exclude = Compile(_config.ExcludePatterns);
        var crawledAt = DateTimeOffset.Now;
        var screenshots = _config.TakeScreenshots ? Path.Combine(runDirectory, "screens") : null;

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = access == null,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        using var http = new HttpClient(access?.Wrap(handler) ?? handler) { Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, _config.NavigationTimeoutMs)) };

        var robots = await RobotsPolicy
            .LoadAsync(http, start, _config.UserAgent, _logger, cancellationToken)
            .ConfigureAwait(false);
        access?.ThrowIfDenied();
        var alternateRows = new Dictionary<string, List<Evidence.EvidenceRecord>>(
            StringComparer.Ordinal
        );
        var sitemap = await SitemapReader
            .ReadAsync(
                http,
                robots.Sitemaps,
                normalizer,
                _config.MaxSitemapUrls,
                _config.UserAgent,
                _logger,
                cancellationToken,
                (source, lang, target, feed) =>
                {
                    if (!alternateRows.TryGetValue(source, out var rows))
                    {
                        if (alternateRows.Count >= _config.MaxSitemapUrls)
                            return;
                        alternateRows[source] = rows = [];
                    }
                    if (rows.Count >= 12)
                        return;
                    var row = Evidence.EvidenceRecord.At("sitemapAlternate", source, feed);
                    row.Put("language", lang);
                    row.Put("url", target);
                    rows.Add(row);
                }
            )
            .ConfigureAwait(false);
        access?.ThrowIfDenied();
        var sitemapSet = sitemap.ToHashSet(StringComparer.Ordinal);

        var frontier = new Frontier(_config.MaxPages, _config.MaxDepth, _config.MaxPerPattern);
        Enqueue(frontier, normalizer, include, exclude, startUrl, 0);
        var visibilityTargets = _config.Visibility.Targets().ToHashSet(StringComparer.Ordinal);
        foreach (var target in visibilityTargets)
            Enqueue(frontier, normalizer, include, exclude, target, 0);
        foreach (var url in sitemapSet)
            Enqueue(frontier, normalizer, include, exclude, url, 0);

        var saved = new ConcurrentDictionary<string, PageSnapshot>(StringComparer.Ordinal);
        Directory.CreateDirectory(PageSpillStore.PagesDirectory(runDirectory));
        var renderSamples = new ConcurrentBag<(string Page, Visibility.VisibilityRender Render)>();
        using var protectedProfile = access == null ? null : new ProtectedBrowserProfile();
        var browsers = await BrowserHost.StartAsync(
            _config,
            _logger,
            protectedProfile?.UserDataDir,
            access == null ? null : start,
            cancellationToken).ConfigureAwait(false);

        try
        {
            using var pageHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                UseCookies = access == null,
                PlaintextStreamFilter = HttpCapture.ObserveConnection
            };
            using var pageHttp = new HttpClient(access?.Wrap(pageHandler) ?? pageHandler) { Timeout = http.Timeout };
            pageHttp.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip, deflate, br");
            var fetcher = new PageFetcher(pageHttp, browsers, _config, normalizer, _logger, screenshots, robots) { Access = access };
            var workers = Enumerable.Range(0, Math.Max(1, _config.Concurrency))
                .Select(id => Task.Run(() => WorkAsync(id, frontier, fetcher, robots, sitemapSet, normalizer, include, exclude, saved, visibilityTargets, renderSamples, runDirectory, cancellationToken), cancellationToken))
                .ToArray();
            await Task.WhenAll(workers).ConfigureAwait(false);
            access?.ThrowIfDenied();
        }
        finally
        {
            await browsers.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var url in sitemapSet)
        {
            if (saved.TryGetValue(url, out var existing))
            {
                var full = PageSpillStore.TryLoadPage(runDirectory, url) ?? existing;
                full.InSitemap = true;
                saved[url] = Persist(runDirectory, full);
                continue;
            }

            var allowed = Uri.TryCreate(url, UriKind.Absolute, out var uri) && robots.IsAllowed(uri);
            saved.TryAdd(url, new PageSnapshot
            {
                Url = url,
                FinalUrl = url,
                InSitemap = true,
                RobotsAllowed = allowed,
                Depth = 0
            });
        }

        foreach (var group in renderSamples.GroupBy(sample => sample.Page, StringComparer.Ordinal))
        {
            if (!saved.TryGetValue(group.Key, out var compact))
                continue;

            var full = PageSpillStore.TryLoadPage(runDirectory, group.Key) ?? compact;
            foreach (var sample in group
                .OrderBy(item => item.Render.RequestUrl, StringComparer.Ordinal)
                .ThenBy(item => item.Render.Mode, StringComparer.Ordinal))
                full.VisibilityRenders.Add(sample.Render);
            saved[group.Key] = Persist(runDirectory, full);
        }

        if (saved.TryGetValue(startUrl, out var home))
        {
            var full = PageSpillStore.TryLoadPage(runDirectory, startUrl) ?? home;
            full.InSitemap = sitemapSet.Contains(startUrl);
            saved[startUrl] = Persist(runDirectory, full);
        }

        _logger.LogInformation("Crawl finished with {Pages} pages", saved.Count);
        foreach (var (source, rows) in alternateRows)
        {
            if (!saved.TryGetValue(source, out var member))
                continue;
            var full = PageSpillStore.TryLoadPage(runDirectory, source) ?? member;
            full.Study.AddRange(rows);
            saved[source] = Persist(runDirectory, full);
        }

        if (robots is RobotsPolicy policy)
        {
            foreach (var url in saved.Keys.ToList())
            {
                var compact = saved[url];
                if (!Uri.TryCreate(compact.Url, UriKind.Absolute, out var target))
                    continue;
                var full = PageSpillStore.TryLoadPage(runDirectory, url) ?? compact;
                full.RobotsDecision = policy.Explain(target);
                saved[url] = Persist(runDirectory, full);
            }
        }

        return new CrawlResult
        {
            StartUrl = startUrl,
            Host = start.Host,
            CrawledAt = crawledAt,
            RunDirectory = runDirectory,
            Pages = saved.Values.OrderBy(page => page.Url, StringComparer.Ordinal).ToList(),
            Patterns = frontier.Patterns().ToList()
        };
    }

    private static PageSnapshot Persist(string runDirectory, PageSnapshot full)
    {
        if (File.Exists(PageSpillStore.PathFor(runDirectory, full.Url)) || full.Document != null || full.Study.Count > 0
            || full.VisibilityRenders.Count > 0 || full.Http != null || full.RobotsDecision != null || full.Navigation != null)
        {
            PageSpillStore.Write(runDirectory, full);
            return PageSpillStore.Compact(full);
        }

        return PageSpillStore.Compact(full);
    }

    private async Task WorkAsync(
        int workerId,
        Frontier frontier,
        PageFetcher fetcher,
        IRobotsPolicy robots,
        HashSet<string> sitemap,
        UrlNormalizer normalizer,
        List<Regex> include,
        List<Regex> exclude,
        ConcurrentDictionary<string, PageSnapshot> saved,
        HashSet<string> visibilityTargets,
        ConcurrentBag<(string Page, Visibility.VisibilityRender Render)> renderSamples,
        string runDirectory,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Worker {Worker} starting", workerId);
        while (!cancellationToken.IsCancellationRequested)
        {
            fetcher.Access?.ThrowIfDenied();
            if (!frontier.TryDequeue(out var item))
            {
                if (frontier.IsFinished)
                    break;

                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                if (saved.ContainsKey(item.Url) && !visibilityTargets.Contains(item.Url))
                    continue;

                if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) || !robots.IsAllowed(uri))
                {
                    saved.TryAdd(item.Url, new PageSnapshot
                    {
                        Url = item.Url,
                        FinalUrl = item.Url,
                        Depth = item.Depth,
                        RobotsAllowed = false,
                        InSitemap = sitemap.Contains(item.Url)
                    });
                    continue;
                }

                _logger.LogInformation("Fetching {Url}", item.Url);
                var snapshots = await fetcher.FetchAsync(item.Url, item.Depth, cancellationToken).ConfigureAwait(false);
                PageSnapshot? content = null;
                foreach (var snapshot in snapshots)
                {
                    snapshot.InSitemap = sitemap.Contains(snapshot.Url);
                    foreach (var render in snapshot.VisibilityRenders)
                        renderSamples.Add((snapshot.Url, render));
                    snapshot.VisibilityRenders.Clear();
                    var compact = Spill(runDirectory, snapshot);
                    if (snapshot.Url == item.Url && visibilityTargets.Contains(item.Url))
                    {
                        saved[item.Url] = compact;
                        content = compact;
                    }
                    else if (saved.TryAdd(snapshot.Url, compact))
                        content = compact;
                    frontier.MarkSeen(snapshot.Url);
                }

                content ??= snapshots.LastOrDefault();
                if (content == null || content.StatusCode is < 200 or >= 300)
                    continue;

                foreach (var link in content.Links.Where(link => !link.External))
                    Enqueue(frontier, normalizer, include, exclude, link.To, item.Depth + 1);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed while fetching {Url}", item.Url);
                saved.TryAdd(item.Url, new PageSnapshot
                {
                    Url = item.Url,
                    FinalUrl = item.Url,
                    Depth = item.Depth,
                    Error = ex.Message,
                    InSitemap = sitemap.Contains(item.Url)
                });
            }
            finally
            {
                frontier.Complete();
            }
        }

        _logger.LogInformation("Worker {Worker} finished", workerId);
    }

    private static PageSnapshot Spill(string runDirectory, PageSnapshot snapshot)
    {
        PageSpillStore.Write(runDirectory, snapshot);
        return PageSpillStore.Compact(snapshot);
    }

    private static void Enqueue(Frontier frontier, UrlNormalizer normalizer, List<Regex> include, List<Regex> exclude, string url, int depth)
    {
        if (include.Count > 0 && !include.Any(pattern => pattern.IsMatch(url)))
            return;
        if (exclude.Any(pattern => pattern.IsMatch(url)))
            return;

        frontier.TryEnqueue(url, depth, normalizer.Template(url));
    }

    private static List<Regex> Compile(IEnumerable<string> patterns)
    {
        return patterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled))
            .ToList();
    }
}
