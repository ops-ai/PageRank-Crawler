using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class ReportCommand
{
    public static void Run(AppConfig config, string[] args)
    {
        if (args.Length is not (2 or 4) || (args.Length == 4 && args[2] != "--neighborhoods") || args.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Usage: report <snapshot.json> <output.xlsx> [--neighborhoods <file>]");

        var input = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        if (!string.Equals(Path.GetExtension(output), ".xlsx", StringComparison.OrdinalIgnoreCase) ||
            FileAliases(input).Intersect(FileAliases(output), StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("Choose an .xlsx output path distinct from the snapshot.");

        var file = args.Length == 4 ? args[3] : config.Crawl.NeighborhoodFile;
        if (!string.IsNullOrWhiteSpace(file) &&
            FileAliases(Path.GetFullPath(file)).Intersect(FileAliases(output), StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("Choose an output path distinct from the neighborhood file.");

        ExcelReport.WriteCopies(RunSnapshotStore.Load(input), [output], NeighborhoodInputs.Load(file));
    }

    // Replacing an intermediate link can redirect the input even if its final target is untouched.
    private static IEnumerable<string> FileAliases(string path)
    {
        // Resolve parent aliases from the root down before following each file link.
        for (var links = 0; links <= 40; links++)
        {
            var current = Path.GetPathRoot(path)!;
            var parts = path[current.Length..].Split(Path.DirectorySeparatorChar);
            for (var index = 0; index < parts.Length; index++)
            {
                var entry = Path.GetFullPath(parts[index], current);
                var isFile = index == parts.Length - 1;
                if (isFile) yield return entry;

                FileSystemInfo info = isFile ? new FileInfo(entry) : new DirectoryInfo(entry);
                if (info.LinkTarget is { } target)
                {
                    // Resolve ".." only after the preceding directory links have been followed.
                    path = Path.Combine(current, target, Path.Combine(parts[(index + 1)..]));
                    break;
                }

                if (isFile) yield break;
                current = entry;
            }
        }

        throw new IOException("Too many symbolic links in report path.");
    }
}
