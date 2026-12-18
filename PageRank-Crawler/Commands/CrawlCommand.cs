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

        Visibility.VisibilityAnalysis.Apply(snapshot, config.Crawl.Visibility);
        Imports.OptionalImports.Apply(snapshot, config.Crawl.Imports);

        var paths = RunSnapshotStore
            .List(RunsRoot(config), start.Host)
            .Where(p =>
                Path.GetFullPath(Path.GetDirectoryName(p)!) != Path.GetFullPath(runDirectory)
            )
            .TakeLast(8);
        Evidence.PhaseTwoHistory.Apply(snapshot, ReadPrior());
        IEnumerable<RunSnapshot> ReadPrior()
        {
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RunSnapshot previous;
                try
                {
                    previous = RunSnapshotStore.Load(path);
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

        try
        {
            await using var store = await Neo4jGraphStore.ConnectAsync(config.Neo4j, cancellationToken).ConfigureAwait(false);
            await store.ReplaceAsync(snapshot, keywords, cancellationToken).ConfigureAwait(false);
            var scores = await store.RunPageRankAsync(cancellationToken).ConfigureAwait(false);
            CrawlAnalyzer.ApplyScores(snapshot, scores, keywords, store.RawPageRankComputed);
            logger.LogInformation("Wrote the crawl to Neo4j");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Neo4j was not updated. Continuing with local scores.");
        }

        await ReportPublisher.SaveAndPublishAsync(snapshot, RunsRoot(config), runDirectory,
            report, logger, cancellationToken).ConfigureAwait(false);
        foreach (var group in snapshot.Issues.GroupBy(issue => issue.Code).OrderByDescending(group => group.Count()))
            logger.LogInformation("{Count} {Code}", group.Count(), group.Key);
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
