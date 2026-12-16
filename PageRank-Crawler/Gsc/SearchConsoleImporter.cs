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
        var end = DateTime.UtcNow.Date.AddDays(-2);
        var start = end.AddDays(-Math.Max(1, config.LookbackDays));
        var import = new GscImport
        {
            Source = $"Search Console API ({config.SiteUrl})",
            StartDate = start.ToString("yyyy-MM-dd"),
            EndDate = end.ToString("yyyy-MM-dd"),
            Pages = await QueryPagesAsync(service, start, end, cancellationToken).ConfigureAwait(false),
            Queries = await QueryQueriesAsync(service, start, end, cancellationToken).ConfigureAwait(false)
        };

        if (includeVisibility)
        {
            var days = (end - start).Days + 1;
            foreach (var first in new[] { start.AddDays(-days), start })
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
        var totals = await QueryAsync(service, start, end, ["date"], cancellationToken).ConfigureAwait(false);
        foreach (var row in totals.Where(r => r.Keys?.Count == 1))
            import.Breakdowns.Add(new("web", "date", row.Keys[0], null, row.Clicks ?? 0, row.Impressions ?? 0));
        import.TotalClicks = totals.Sum(r => r.Clicks ?? 0);
        import.TotalImpressions = totals.Sum(r => r.Impressions ?? 0);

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

    private async Task<List<Models.GscQueryRow>> QueryQueriesAsync(SearchConsoleService service, DateTime start, DateTime end, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(service, start, end, ["page", "query"], cancellationToken).ConfigureAwait(false);
        return rows.Select(row => new Models.GscQueryRow
        {
            Page = row.Keys?.ElementAtOrDefault(0) ?? "",
            Query = row.Keys?.ElementAtOrDefault(1) ?? "",
            Clicks = row.Clicks ?? 0,
            Impressions = row.Impressions ?? 0,
            Ctr = row.Ctr ?? 0,
            Position = row.Position ?? 0
        }).Where(row => row.Page.Length > 0 && row.Query.Length > 0).ToList();
    }

    private async Task<List<ApiDataRow>> QueryAsync(SearchConsoleService service, DateTime start, DateTime end, IList<string> dimensions, CancellationToken cancellationToken, string searchType = "web")
    {
        var collected = new List<ApiDataRow>();
        var startRow = 0;
        while (collected.Count < 100_000)
        {
            var request = new SearchAnalyticsQueryRequest
            {
                StartDate = start.ToString("yyyy-MM-dd"),
                EndDate = end.ToString("yyyy-MM-dd"),
                Dimensions = dimensions,
                RowLimit = 25000,
                StartRow = startRow,
                Type = searchType
            };
            var response = await service.Searchanalytics.Query(request, config.SiteUrl).ExecuteAsync(cancellationToken).ConfigureAwait(false);
            var rows = response.Rows ?? [];
            if (rows.Count == 0)
                break;

            collected.AddRange(rows);
            if (rows.Count < 25000)
                break;

            startRow += rows.Count;
        }

        return collected;
    }
}
