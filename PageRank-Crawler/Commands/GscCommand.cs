using System.Net;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class GscCommand
{
    public static async Task RunAsync(AppConfig config, ILogger logger, string[] args, CancellationToken cancellationToken)
    {
        string? csvDirectory = null;
        if (args.Length > 0)
        {
            if (args[0] != "--csv" || args.Length < 2)
                throw new InvalidOperationException("gsc takes no arguments, or --csv <folder> with a Search Console export.");
            csvDirectory = Path.GetFullPath(args[1]);
        }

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

        var import = csvDirectory == null
            ? await new SearchConsoleImporter(config.Gsc, logger).ImportAsync(candidates, cancellationToken, snapshot.Visibility != null).ConfigureAwait(false)
            : SearchConsoleCsvReader.Read(csvDirectory);
        snapshot.Gsc = GscInsights.KeepCrawledHosts(import, normalizer);
        foreach (var host in snapshot.Gsc.OtherHosts)
            logger.LogInformation("Left out {Urls} URLs on {Host} ({Clicks:0} clicks): the crawl did not cover that host", host.Urls, host.Host, host.Clicks);
        logger.LogInformation("Joining {Pages} page rows and {Queries} query rows from {Source}", import.Pages.Count, import.Queries.Count, import.Source);
        GscInsights.Apply(snapshot, import, config.Gsc, normalizer, keywords);

        Visibility.VisibilityAnalysis.ApplyGsc(snapshot, import);

        using (var handler = new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, config.Crawl.NavigationTimeoutMs)) })
            await UnreachedUrlChecker.CheckAsync(snapshot, http, config.Crawl.UserAgent, logger, cancellationToken).ConfigureAwait(false);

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
        ExcelReport.Write(snapshot, Path.Combine(runDirectory, $"{snapshot.Host}.xlsx"));
        logger.LogInformation("Updated {Report} with Search Console data", reportPath);
    }
}
