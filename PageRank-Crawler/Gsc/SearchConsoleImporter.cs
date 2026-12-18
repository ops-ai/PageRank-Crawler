using System.Globalization;
using Google.Apis.Auth.OAuth2;
using Google.Apis.SearchConsole.v1;
using Google.Apis.SearchConsole.v1.Data;
using Google.Apis.Services;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;

namespace PageRank_Crawler.Gsc;

public sealed class SearchConsoleImporter(GscConfig config, ILogger logger)
{
    public async Task<GscImport> ImportAsync(IReadOnlyList<string> inspectionCandidates, CancellationToken cancellationToken, bool includeVisibility = false)
    {
        if (string.IsNullOrWhiteSpace(config.SiteUrl) || string.IsNullOrWhiteSpace(config.CredentialsPath))
            throw new InvalidOperationException("Set Gsc:SiteUrl and Gsc:CredentialsPath in appsettings.json, appsettings.local.json, or PAGERANK_Gsc__SiteUrl and PAGERANK_Gsc__CredentialsPath.");

        if (!File.Exists(config.CredentialsPath))
            throw new FileNotFoundException("Search Console credentials file was not found.", config.CredentialsPath);

        var loaded = await CredentialFactory.FromFileAsync<ServiceAccountCredential>(config.CredentialsPath, cancellationToken).ConfigureAwait(false);
        var credential = loaded.ToGoogleCredential().CreateScoped(SearchConsoleService.Scope.WebmastersReadonly);
        using var service = new SearchConsoleService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "PageRank-Crawler"
        });

        return await ImportFromServiceAsync(service, inspectionCandidates, cancellationToken, includeVisibility).ConfigureAwait(false);
    }

    internal async Task<GscImport> ImportFromServiceAsync(SearchConsoleService service, IReadOnlyList<string> inspectionCandidates, CancellationToken cancellationToken, bool includeVisibility = false)
    {
        // Search Analytics dates are inclusive and use Pacific time. Reuse the property date
        // series for both freshness and totals. Sparse traffic must not move the baseline far back.
        var days = Math.Max(1, config.LookbackDays);
        var yesterday = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Los_Angeles").Date.AddDays(-1);
        var daily = await QueryAsync(service, yesterday.AddDays(-2 * days - 6), yesterday, ["date"], cancellationToken).ConfigureAwait(false);
        var dates = daily.Where(row => row.Keys?.Count == 1 && row.Clicks != null && row.Impressions != null)
            .ToDictionary(row => DateTime.ParseExact(row.Keys[0], "yyyy-MM-dd", CultureInfo.InvariantCulture));
        var latest = dates.Keys.Where(date => date >= yesterday.AddDays(-6) && date <= yesterday).Select(date => (DateTime?)date).Max();
        var end = latest ?? yesterday.AddDays(-2);
        var start = end.AddDays(1 - days);
        var previousStart = start.AddDays(-days);
        var previousEnd = start.AddDays(-1);
        var import = new GscImport
        {
            Source = $"Search Console API ({config.SiteUrl})",
            StartDate = Iso(start),
            EndDate = Iso(end),
            PreviousStartDate = Iso(previousStart),
            PreviousEndDate = Iso(previousEnd),
            Pages = await QueryPagesAsync(service, start, end, cancellationToken).ConfigureAwait(false)
        };
        if (latest == null)
            import.QueryWarnings.Add("No final property date in the last week. Using a provisional window ending three days ago (Pacific).");
        foreach (var first in new[] { start, previousStart })
        {
            var last = first.AddDays(days - 1);
            var observed = dates.Where(pair => pair.Key >= first && pair.Key <= last).ToList();
            if (observed.Count < days)
                import.QueryWarnings.Add($"{Iso(first)} to {Iso(last)}: {observed.Count}/{days} property dates returned. Missing days may have no traffic or unavailable data.");
            if (first == start)
            {
                foreach (var (date, row) in observed.OrderBy(pair => pair.Key))
                {
                    import.Breakdowns.Add(new("web", "date", Iso(date), null, row.Clicks!.Value, row.Impressions!.Value));
                    import.TotalClicks += row.Clicks.Value;
                    import.TotalImpressions += row.Impressions.Value;
                }
            }
            var properties = first == start ? import.PropertyQueries : import.PreviousPropertyQueries;
            var pairs = first == start ? import.Queries : import.PreviousQueries;
            await ReadRankingsAsync(service, first, last, properties, false, import.QueryWarnings, cancellationToken).ConfigureAwait(false);
            await ReadRankingsAsync(service, first, last, pairs, true, import.QueryWarnings, cancellationToken).ConfigureAwait(false);
        }
        foreach (var warning in import.QueryWarnings)
            logger.LogWarning("Search Console coverage: {Warning}", warning);

        if (includeVisibility)
        {
            foreach (var first in new[] { previousStart, start })
            {
                var last = first.AddDays(days - 1);
                var sample = await QueryAsync(service, first, last, ["page", "query", "device", "country"], cancellationToken);
                foreach (var row in sample.Where(r => r.Keys?.Count == 4))
                {
                    import.VisibilitySlices.Add(new(row.Keys[0], row.Keys[1], row.Keys[2], row.Keys[3],
                        DateOnly.FromDateTime(first), DateOnly.FromDateTime(last),
                        row.Clicks ?? 0, row.Impressions ?? 0, import.Source));
                }
            }
        }
        foreach (var dimension in new[] { "date", "country", "device" })
        {
            var rows = await QueryAsync(service, start, end, ["page", dimension], cancellationToken).ConfigureAwait(false);
            import.Breakdowns.AddRange(rows.Where(r => r.Keys?.Count == 2)
                .Select(r => new Models.SearchBreakdown("web", dimension, r.Keys[1], r.Keys[0], r.Clicks ?? 0, r.Impressions ?? 0)));
        }
        var images = await QueryAsync(service, start, end, ["page"], cancellationToken, "image").ConfigureAwait(false);
        import.Breakdowns.AddRange(images.Where(r => r.Keys?.Count == 1)
            .Select(r => new Models.SearchBreakdown("image", "page", r.Keys[0], r.Keys[0], r.Clicks ?? 0, r.Impressions ?? 0)));
        var candidates = inspectionCandidates.Take(Math.Max(0, config.InspectionLimit)).ToList();
        foreach (var url in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await service.UrlInspection.Index.Inspect(new InspectUrlIndexRequest
                {
                    InspectionUrl = url,
                    SiteUrl = config.SiteUrl
                }).ExecuteAsync(cancellationToken).ConfigureAwait(false);

                var status = response.InspectionResult?.IndexStatusResult;
                import.Inspections.Add(new GscInspection
                {
                    Url = url,
                    InspectedAt = DateTimeOffset.UtcNow,
                    CrawledAs = status?.CrawledAs,
                    PageFetchState = status?.PageFetchState,
                    CoverageState = status?.CoverageState ?? "",
                    Verdict = status?.Verdict ?? "",
                    GoogleCanonical = status?.GoogleCanonical ?? "",
                    LastCrawlTime = status?.LastCrawlTimeRaw ?? ""
                });
            }
            catch (Google.GoogleApiException ex) when ((int)ex.HttpStatusCode == 429)
            {
                logger.LogWarning("URL Inspection quota was reached after {Count} URLs", import.Inspections.Count);
                break;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "URL Inspection failed for {Url}", url);
            }
        }

        logger.LogInformation("Imported {Pages} pages, {Queries} query rows, and {Inspections} inspections", import.Pages.Count, import.Queries.Count, import.Inspections.Count);
        return import;
    }

    private async Task<List<GscPageMetric>> QueryPagesAsync(SearchConsoleService service, DateTime start, DateTime end, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(service, start, end, ["page"], cancellationToken).ConfigureAwait(false);
        return rows.Select(row => new GscPageMetric
        {
            Url = row.Keys?.FirstOrDefault() ?? "",
            Clicks = row.Clicks ?? 0,
            Impressions = row.Impressions ?? 0,
            Ctr = row.Ctr ?? 0,
            Position = row.Position ?? 0
        }).Where(row => row.Url.Length > 0).ToList();
    }

    private static string Iso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task ReadRankingsAsync(SearchConsoleService service, DateTime start, DateTime end,
        List<Models.GscQueryRow> target, bool paired, List<string> warnings, CancellationToken cancellationToken)
    {
        string[] dimensions = paired ? ["page", "query"] : ["query"];
        var rows = await QueryAsync(service, start, end, dimensions, cancellationToken, warnings: warnings).ConfigureAwait(false);
        var seen = new HashSet<(string Page, string Query)>();
        foreach (var row in rows)
        {
            if (row.Keys?.Count != dimensions.Length || row.Keys.Any(string.IsNullOrWhiteSpace) ||
                row.Clicks is not >= 0 || row.Impressions is not > 0 || row.Ctr is not (>= 0 and <= 1) || row.Position is not >= 1)
                continue;
            // Click ties have arbitrary order. A key can repeat at a pagination boundary.
            var page = paired ? row.Keys[0] : "";
            var query = row.Keys[^1];
            if (!seen.Add((page, query))) continue;
            target.Add(new()
            {
                Page = page,
                Query = query,
                Clicks = row.Clicks.Value,
                Impressions = row.Impressions.Value,
                Ctr = row.Ctr.Value,
                Position = row.Position.Value
            });
        }
        var label = $"{Iso(start)} to {Iso(end)} {string.Join("/", dimensions)}";
        if (target.Count < rows.Count)
            warnings.Add($"{label}: skipped {rows.Count - target.Count} duplicate or invalid rows (check keys and metrics).");
        if (rows.Count == 0)
            warnings.Add($"{label}: no rows returned. Missing ranks are unknown.");
    }

    private async Task<List<ApiDataRow>> QueryAsync(SearchConsoleService service, DateTime start, DateTime end,
        IList<string> dimensions, CancellationToken cancellationToken, string searchType = "web", List<string>? warnings = null)
    {
        var collected = new List<ApiDataRow>();
        while (collected.Count < 100_000)
        {
            var request = new SearchAnalyticsQueryRequest
            {
                StartDate = Iso(start),
                EndDate = Iso(end),
                DataState = "final",
                AggregationType = dimensions.Contains("page") ? "byPage" : "byProperty",
                Dimensions = dimensions,
                RowLimit = 25000,
                StartRow = collected.Count,
                Type = searchType
            };
            SearchAnalyticsQueryResponse response;
            try
            {
                response = await service.Searchanalytics.Query(request, config.SiteUrl).ExecuteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (warnings != null && !cancellationToken.IsCancellationRequested &&
                ex is Google.GoogleApiException or HttpRequestException or TaskCanceledException)
            {
                var reason = ex is Google.GoogleApiException api ? $"HTTP {(int)api.HttpStatusCode}" : ex.GetType().Name;
                warnings.Add($"{Iso(start)} to {Iso(end)} {string.Join("/", dimensions)}: request failed ({reason}) after {collected.Count} rows. Coverage is partial.");
                break;
            }
            var rows = response.Rows ?? [];
            collected.AddRange(rows);
            if (rows.Count < request.RowLimit)
                break;
        }

        if (collected.Count >= 100_000)
            warnings?.Add($"{Iso(start)} to {Iso(end)} {string.Join("/", dimensions)}: reached the 100,000-row import limit. Results may be incomplete.");
        return collected;
    }
}
