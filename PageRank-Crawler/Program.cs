using Microsoft.Extensions.Logging;
using NLog.Extensions.Logging;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;

namespace PageRank_Crawler;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancellation.Cancel();
        }

        if (args is ["diff" or "whatif", ..])
            return await DispatchAsync(args, cancellation.Token).ConfigureAwait(false);

        Console.CancelKeyPress += Cancel;
        try
        {
            return await DispatchAsync(args, cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    internal static async Task<int> DispatchAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return args.Length == 0 ? 1 : 0;
        }

        using var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole().AddNLog().SetMinimumLevel(LogLevel.Information));
        var logger = loggerFactory.CreateLogger("PageRank");
        try
        {
            if (args[0] == "benchmark")
            {
                Benchmark.BenchmarkCommand.Run(args[1..], cancellationToken);
                return 0;
            }

            if (args[0] == "serp")
                return await Serp.SerpCommand.RunAsync(args[1..], cancellationToken).ConfigureAwait(false);

            if (args[0] == "authority")
            {
                AuthorityCommand.Run(args[1..], cancellationToken);
                return 0;
            }

            if (args[0] == "authority-history")
            {
                AuthorityHistoryCommand.Run(args[1..], cancellationToken);
                return 0;
            }

            var config = ConfigLoader.Load();
            if (args[0].StartsWith("http://", StringComparison.OrdinalIgnoreCase) || args[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                await CrawlCommand.RunAsync(config, logger, args[0], cancellationToken, args[1..]).ConfigureAwait(false);
                return 0;
            }

            switch (args[0])
            {
                case "graph-retention":
                    await GraphRetentionCommand.RunAsync(config.Neo4j, args[1..], cancellationToken);
                    return 0;
                case "crawl":
                    if (args.Length < 2)
                        throw new InvalidOperationException("crawl needs a start URL.");
                    await CrawlCommand.RunAsync(config, logger, args[1], cancellationToken, args[2..]).ConfigureAwait(false);
                    return 0;
                case "gsc":
                    await GscCommand.RunAsync(config, logger, args.Skip(1).ToArray(), cancellationToken).ConfigureAwait(false);
                    return 0;
                case "report":
                    ReportCommand.Run(config, args[1..], cancellationToken);
                    return 0;
                case "diff":
                    DiffCommand.Run(config, logger, args.Skip(1).ToArray());
                    return 0;
                case "whatif":
                    if (args.Length != 2 && args is not [_, _, "--snapshot", _])
                        throw new InvalidOperationException("Use whatif edits.csv or whatif reviewed.xlsx --snapshot snapshot.json.");
                    WhatIfCommand.Run(config, logger, args[1], args.Length == 4 ? args[3] : null);
                    return 0;
                default:
                    PrintHelp();
                    return 1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (args is ["report", var input, var output, ..])
            {
                var options = string.Concat(args.Skip(3).Select((arg, i) => i % 2 == 0 ? $" {arg}" : $" \"{arg}\""));
                logger.LogWarning("Workbook replay cancelled. Retry with report \"{Snapshot}\" \"{Report}\"{Options}", input, output, options);
            }
            else
                logger.LogWarning("Command cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Message}", ex.Message);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            PageRank crawler

              graph-retention <origin> <environment> [--keep <N>] [--apply <preview-hash>]
                              Preview Neo4j retention. See docs/graph-retention.md before applying.
              crawl <url>     Crawl a site as Googlebot Smartphone and write a report
              <url>           Same as crawl
              gsc             Import Search Console and join it to the latest crawl
              gsc --csv <dir> Same, from the CSV files of a Search Console export
              report <snapshot.json> <output.xlsx>  Rebuild a workbook offline from a saved crawl
              authority <snapshot.json> <new.xlsx> [--observations <file.json>]  Compare internal authority offline
              authority-history <manifest.json> <history.json>  Replay dated authority comparisons offline
              serp plan <config.json>                     Preview mobile organic search count offline
              serp collect <config.json> <dir> --budget <0-40>  Use SerpApi and fetch public landing pages
              serp replay <dir> [snapshot.json]           Rebuild comparison offline
              benchmark <manifest.json> <new-report.json>   Evaluate earlier suggestions against later crawls offline
              diff [host]     Compare the two latest crawls, or pass two snapshot.json paths
              whatif <edits.csv|reviewed.xlsx> [--snapshot <file>]   Estimate local link effects

            Workbook options for crawl, <url>, gsc and report:
              --profile quick|standard|full          Quick technical summary, standard audit or full audit with link simulations.
                                                     Overrides Crawl:AnalysisProfile (default full).
              --search-plan <file>                   Brand terms, query targets, redirects and priority store URLs.
              --baseline <snapshot.json>             Compare a launch candidate with a separate production crawl.
              --locations off|cities|neighborhoods   Choose location planning for this run.
              --keywords <file>                      Use one target phrase per line.
              --neighborhoods <file>                 Optional geographic overrides.
              --discovery-radius <miles>             Maximum search radius (default 5).
              --locations-per-area <count>           Nearest eligible destinations (default 3).
              --refresh-geography                    Refresh the Overture cache, including during replay.
            Neighborhood mode downloads public geography on first crawl or GSC refresh.
            Offline reports reuse saved geography unless --refresh-geography is specified.
            Cities use structured addresses. Without a mode or file, location planning is off.
            Configure defaults with Crawl:LocationMode and Crawl:NeighborhoodFile.

            Configuration is read from appsettings.json. Override with appsettings.local.json
            or environment variables such as PAGERANK_Neo4j__Password and PAGERANK_Crawl__MaxPages.
            """);
    }
}
