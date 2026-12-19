using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class ReportCommand
{
    public static void Run(AppConfig config, string[] args, CancellationToken cancellationToken = default)
    {
        if (args.Length < 2 || args.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Usage: report <snapshot.json> <output.xlsx> [--profile quick|standard|full] [--locations off|cities|neighborhoods] [--neighborhoods <file>] [--keywords <file>] [--discovery-radius <miles>] [--locations-per-area <count>] [--refresh-geography] [--search-plan <file>] [--baseline <snapshot.json>]");

        var input = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        var report = ReportOptions.Parse(config.Crawl, args[2..]);
        ReportPublisher.Replay(input, output, report, CrawlCommand.RunsRoot(config), cancellationToken);
    }
}
