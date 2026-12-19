using Microsoft.Extensions.Logging;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class WhatIfCommand
{
    public static void Run(AppConfig config, ILogger logger, string csvPath, string? snapshotPath = null)
    {
        var latest = snapshotPath ?? RunSnapshotStore.Latest(CrawlCommand.RunsRoot(config), null)
            ?? throw new InvalidOperationException("No crawl snapshot was found. Run a crawl before a what-if.");

        var snapshot = RunSnapshotStore.Load(latest);
        if (snapshot.Host.IndexOfAny(['/', '\\']) >= 0) throw new InvalidDataException("Invalid snapshot host.");
        if (Path.GetExtension(csvPath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            if (snapshotPath == null) throw new InvalidOperationException("Specify --snapshot when exporting reviewed edits.");
            csvPath = ReviewedLinks.Export(csvPath, snapshot);
            logger.LogInformation("Exported accepted edits to {Csv}", csvPath);
        }
        var warnings = new List<string>();
        var rows = WhatIfEngine.Apply(snapshot, WhatIfEngine.ReadCsv(csvPath), warnings);
        var path = Path.Combine(Directory.GetCurrentDirectory(), $"{snapshot.Host}-whatif.xlsx");
        if (snapshotPath != null)
            path = Path.ChangeExtension(csvPath, ".whatif.xlsx");
        if (Path.GetFullPath(path).Equals(Path.GetFullPath(latest), StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(path).Equals(Path.GetFullPath(csvPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose separate input and output paths.");
        ExcelReport.WriteWhatIf(rows, warnings, path);

        foreach (var warning in warnings)
            logger.LogWarning("{Warning}", warning);

        logger.LogInformation("Wrote {Report}", path);
        foreach (var row in rows.Take(15))
            logger.LogInformation("{Url} {Before:0.0000} -> {After:0.0000} ({Delta:+0.0000;-0.0000;0})", row.Url, row.Before, row.After, row.Delta);
    }
}
