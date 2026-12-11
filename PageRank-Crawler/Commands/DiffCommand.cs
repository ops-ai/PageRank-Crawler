using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class DiffCommand
{
    public static void Run(AppConfig config, ILogger logger, string[] args)
    {
        string olderPath;
        string newerPath;
        if (args.Length >= 2)
        {
            olderPath = args[0];
            newerPath = args[1];
        }
        else
        {
            var snapshots = RunSnapshotStore.List(CrawlCommand.RunsRoot(config), args.FirstOrDefault());
            if (snapshots.Count < 2)
                throw new InvalidOperationException("Need two crawl snapshots. Run the crawler twice, or pass the two snapshot.json paths.");

            olderPath = snapshots[^2];
            newerPath = snapshots[^1];
        }

        var older = RunSnapshotStore.Load(olderPath);
        var newer = RunSnapshotStore.Load(newerPath);
        var diff = DiffBuilder.Compare(older, newer);
        var path = Path.Combine(Directory.GetCurrentDirectory(), $"{newer.Host}-diff.xlsx");
        ExcelReport.WriteDiff(diff, path);
        logger.LogInformation("Compared {Older} with {Newer}", olderPath, newerPath);
        logger.LogInformation("{Added} pages added, {Removed} removed, {Changed} field changes, {Movers} PageRank moves, {Opened} issues opened, {Closed} issues closed",
            diff.Added.Count, diff.Removed.Count, diff.Changed.Count, diff.Movers.Count, diff.Opened.Count, diff.Closed.Count);
        logger.LogInformation("Wrote {Report}", path);
    }
}
