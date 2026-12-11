using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class GscCommand
{
    public static async Task RunAsync(AppConfig config, ILogger logger, CancellationToken cancellationToken)
    {
        var latest = RunSnapshotStore.Latest(CrawlCommand.RunsRoot(config), null)
            ?? throw new InvalidOperationException("No crawl snapshot was found. Run a crawl before importing Search Console data.");

        var snapshot = RunSnapshotStore.Load(latest);
        var keywords = CrawlCommand.LoadKeywords(config, logger);
        var normalizer = new UrlNormalizer(new Uri(snapshot.StartUrl), config.Crawl.IgnoredQueryParameters, config.Crawl.HostAliases);
        var candidates = snapshot.Pages
            .OrderByDescending(page => page.IndexablePageRank)
            .ThenByDescending(page => page.Impressions)
            .Select(page => page.Url)
            .ToList();

        var import = await new SearchConsoleImporter(config.Gsc, logger).ImportAsync(candidates, cancellationToken).ConfigureAwait(false);
        GscInsights.Apply(snapshot, import, config.Gsc, normalizer, keywords);

        try
        {
            await using var store = await Neo4jGraphStore.ConnectAsync(config.Neo4j, cancellationToken).ConfigureAwait(false);
            await store.UpdateGscAsync(snapshot, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Wrote Search Console metrics to Neo4j");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Neo4j was not updated with Search Console metrics.");
        }

        var runDirectory = Path.GetDirectoryName(latest) ?? CrawlCommand.RunsRoot(config);
        await RunSnapshotStore.SaveAsync(snapshot, runDirectory, cancellationToken).ConfigureAwait(false);
        var reportPath = Path.Combine(Directory.GetCurrentDirectory(), $"{snapshot.Host}.xlsx");
        ExcelReport.Write(snapshot, reportPath);
        logger.LogInformation("Updated {Report} with Search Console data", reportPath);
    }
}
