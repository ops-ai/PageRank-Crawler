using Microsoft.Extensions.Logging;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Graph;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class CrawlCommand
{
    public static async Task RunAsync(AppConfig config, ILogger logger, string url, CancellationToken cancellationToken = default,
        string[]? options = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = ReportOptions.Parse(config.Crawl, options ?? []);
        var start = new Uri(url);
        var runDirectory = Path.Combine(RunsRoot(config), start.Host, DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(runDirectory);

        config.Crawl.Visibility = Visibility.VisibilityInputs.Load(config.Crawl.VisibilityFile, new(start,  config.Crawl.IgnoredQueryParameters, config.Crawl.HostAliases));
        var keywords = LoadKeywords(config, logger, report.KeywordFile);
        var crawl = await new CrawlRunner(config.Crawl, logger).RunAsync(start, runDirectory, cancellationToken).ConfigureAwait(false);
        var snapshot = new CrawlAnalyzer(config.Crawl).Analyze(crawl, keywords);
        snapshot.EvidenceDirectory = runDirectory;

        Visibility.VisibilityAnalysis.Apply(snapshot, config.Crawl.Visibility, runDirectory);
        foreach (var page in snapshot.Pages)
        {
            page.Document = null;
            page.Study = [];
        }
        Imports.OptionalImports.Apply(snapshot, config.Crawl.Imports);

        var paths = RunSnapshotStore
            .List(RunsRoot(config), start.Host)
            .Where(p =>
                Path.GetFullPath(Path.GetDirectoryName(p)!) != Path.GetFullPath(runDirectory)
            )
            .TakeLast(8);
        Evidence.PhaseTwoHistory.Apply(snapshot, ReadPrior(), runDirectory);
        foreach (var page in snapshot.Pages)
        {
            page.Document = null;
            page.Study = [];
        }
        IEnumerable<RunSnapshot> ReadPrior()
        {
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RunSnapshot previous;
                try
                {
                    previous = RunSnapshotStore.Load(path, hydrateEvidence: false);
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or System.Text.Json.JsonException
                                or InvalidDataException
                    )
                {
                    logger.LogWarning(ex, "Skipping unreadable historical snapshot {Path}", path);
                    var skip = Evidence.EvidenceRecord.At(
                        "historyGap",
                        Path.GetFileName(Path.GetDirectoryName(path)) ?? "",
                        "historical snapshot"
                    );
                    skip.Put("reason", ex.GetType().Name);
                    snapshot.Study.Add(skip);
                    continue;
                }
                yield return previous;
            }
        }

        snapshot.GraphRunId = Guid.NewGuid().ToString("N");
        snapshot.GraphEnvironment = config.Neo4j.Environment.Trim();
        snapshot.GraphStatus = config.Neo4j.Enabled ? "Unconfirmed" : "Disabled";
        var graph = await TryPublishGraphAsync(config.Neo4j, snapshot, logger, cancellationToken);
        if (graph != null)
        {
            snapshot.GraphStatus = "Complete";
            snapshot.GdsEditorialLouvainStatus = graph.LouvainStatus;
            snapshot.GdsEditorialLouvain = graph.Communities;
            var scores = graph.Scores;
            if (scores is { Raw: true } or { Weighted: true })
                CrawlAnalyzer.ApplyScores(snapshot, scores.Values, keywords, scores.Raw, scores.Weighted);
            logger.LogInformation("Stored Neo4j crawl {RunId} in {Environment}", snapshot.GraphRunId, snapshot.GraphEnvironment);
        }
        cancellationToken.ThrowIfCancellationRequested();

        await ReportPublisher.SaveAndPublishAsync(snapshot, RunsRoot(config), runDirectory,
            report, logger, cancellationToken).ConfigureAwait(false);
        foreach (var group in snapshot.Issues.GroupBy(issue => issue.Code).OrderByDescending(group => group.Count()))
            logger.LogInformation("{Count} {Code}", group.Count(), group.Key);
    }

    internal static async Task<PublishedGraph?> TryPublishGraphAsync(Neo4jConfig config, RunSnapshot snapshot,
        ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!config.Enabled) return null;
        try
        {
            await using var store = await Neo4jGraphStore.ConnectAsync(config, cancellationToken);
            return await store.PublishAsync(snapshot, config, logger, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Neo4j run {RunId} could not be confirmed ({Failure}). Continuing with the local snapshot.",
                snapshot.GraphRunId, ex.GetType().Name);
            return null;
        }
    }

    public static string RunsRoot(AppConfig config)
    {
        return Path.IsPathRooted(config.Crawl.RunsDirectory)
            ? config.Crawl.RunsDirectory
            : Path.Combine(Directory.GetCurrentDirectory(), config.Crawl.RunsDirectory);
    }

    public static List<string> LoadKeywords(AppConfig config, ILogger logger, string? file = null)
    {
        var path = file == null ? ConfigLoader.ResolveExistingPath(config.Crawl.KeywordsFile) : Path.GetFullPath(file);
        if (!File.Exists(path))
        {
            logger.LogWarning("Keyword file {Path} was not found; keyword reports will be empty", path);
            return [];
        }

        return ReadKeywords(path);
    }

    internal static List<string> ReadKeywords(string path) => File.ReadLines(path)
        .Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
