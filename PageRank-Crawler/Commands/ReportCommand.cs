using PageRank_Crawler.Configuration;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

public static class ReportCommand
{
    public static void Run(AppConfig config, string[] args)
    {
        if (args.Length != 2 || args.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Usage: report <snapshot.json> <output.xlsx>");

        var input = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        if (!string.Equals(Path.GetExtension(output), ".xlsx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(input, output, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(File.ResolveLinkTarget(input, returnFinalTarget: true)?.FullName, output, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .xlsx output path distinct from the snapshot.");

        ExcelReport.Write(RunSnapshotStore.Load(input), output);
    }
}
