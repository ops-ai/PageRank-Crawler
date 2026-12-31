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
        cancellationToken.ThrowIfCancellationRequested();
        var report = ReportOptions.Parse(config.Crawl, args, allowCsv: true);
        var csvDirectory = report.Csv == null ? null : Path.GetFullPath(report.Csv);

        var latest = RunSnapshotStore.Latest(CrawlCommand.RunsRoot(config), null)
            ?? throw new InvalidOperationException("No crawl snapshot was found. Run a crawl before importing Search Console data.");

        var snapshot = RunSnapshotStore.Load(latest, hydrateEvidence: false);
        if (snapshot.GraphEnvironment != null && snapshot.GraphEnvironment != config.Neo4j.Environment.Trim())
            throw new InvalidOperationException("Latest snapshot belongs to a different environment. Select the matching runs directory and Neo4j environment.");
        var original = ReportPublisher.Version(snapshot);
        var keywords = report.KeywordFile == null && snapshot.Keywords.Count > 0
            ? snapshot.Keywords : CrawlCommand.LoadKeywords(config, logger, report.KeywordFile);
        snapshot.Keywords = keywords;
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

        var runDirectory = Path.GetDirectoryName(latest) ?? CrawlCommand.RunsRoot(config);
        await ReportPublisher.SaveAndPublishAsync(snapshot, CrawlCommand.RunsRoot(config), runDirectory,
            report, logger, cancellationToken, original).ConfigureAwait(false);

        if (!config.Neo4j.Enabled) return;
        if (snapshot.GraphStatus != "Complete")
        {
            logger.LogWarning("Skipping Neo4j search import. This snapshot has no completed graph in the selected environment.");
            return;
        }
        try
        {
            await using var store = await Neo4jGraphStore.ConnectAsync(config.Neo4j, cancellationToken);
            await store.UpdateGscAsync(snapshot, config.Neo4j, cancellationToken);
            logger.LogInformation("Wrote Search Console metrics to Neo4j crawl {RunId}", snapshot.GraphRunId);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Could not confirm Search Console metrics for graph {RunId} ({Failure}). Local import saved.",
                snapshot.GraphRunId, ex.GetType().Name);
        }
    }
}
