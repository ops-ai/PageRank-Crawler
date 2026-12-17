using Microsoft.Extensions.Logging;
using NLog.Extensions.Logging;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;

namespace PageRank_Crawler;

public static class Program
{
    public static async Task<int> Main(string[] args)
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
            var config = ConfigLoader.Load();
            if (args[0].StartsWith("http://", StringComparison.OrdinalIgnoreCase) || args[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                await CrawlCommand.RunAsync(config, logger, args[0]).ConfigureAwait(false);
                return 0;
            }

            switch (args[0])
            {
                case "crawl":
                    if (args.Length < 2)
                        throw new InvalidOperationException("crawl needs a start URL.");
                    await CrawlCommand.RunAsync(config, logger, args[1]).ConfigureAwait(false);
                    return 0;
                case "gsc":
                    await GscCommand.RunAsync(config, logger, args.Skip(1).ToArray(), CancellationToken.None).ConfigureAwait(false);
                    return 0;
                case "report":
                    ReportCommand.Run(config, args[1..]);
                    return 0;
                case "diff":
                    DiffCommand.Run(config, logger, args.Skip(1).ToArray());
                    return 0;
                case "whatif":
                    if (args.Length < 2)
                        throw new InvalidOperationException("whatif needs a CSV file of link edits.");
                    WhatIfCommand.Run(config, logger, args[1]);
                    return 0;
                default:
                    PrintHelp();
                    return 1;
            }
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

              crawl <url>     Crawl a site as Googlebot Smartphone and write a report
              <url>           Same as crawl
              gsc             Import Search Console and join it to the latest crawl
              gsc --csv <dir> Same, from the CSV files of a Search Console export
              report <snapshot.json> <output.xlsx>  Rebuild a workbook offline from a saved crawl
              diff [host]     Compare the two latest crawls, or pass two snapshot.json paths
              whatif <file>   Recompute indexable PageRank after link edits in a CSV

            Configuration is read from appsettings.json. Override with appsettings.local.json
            or environment variables such as PAGERANK_Neo4j__Password and PAGERANK_Crawl__MaxPages.
            """);
    }
}
