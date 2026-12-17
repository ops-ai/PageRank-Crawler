using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class ReportCommand
{
    public static void Run(AppConfig config, string[] args, CancellationToken cancellationToken = default)
    {
        if (args.Length is not (2 or 4) || (args.Length == 4 && args[2] != "--neighborhoods") || args.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Usage: report <snapshot.json> <output.xlsx> [--neighborhoods <file>]");

        var input = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        var file = args.Length == 4 ? args[3] : config.Crawl.NeighborhoodFile;
        ReportPublisher.Replay(input, output, file, CrawlCommand.RunsRoot(config), cancellationToken);
    }
}
