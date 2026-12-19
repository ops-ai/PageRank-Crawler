using PageRank_Crawler.Analysis;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Commands;

internal static class AuthorityCommand
{
    internal static void Run(string[] args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (args is not ([_, _] or [_, _, "--observations", _]) ||
            !Path.GetExtension(args[1]).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use authority snapshot.json new.xlsx [--observations file.json].");

        var output = Path.GetFullPath(args[1]);
        if (File.Exists(output)) throw new IOException("Choose a new .xlsx path.");
        var run = RunSnapshotStore.Load(args[0]);
        var graph = AuthorityGraph.Build(run, token);
        var matches = AuthorityCalibration.Match(run, graph, args.Length == 4 ? AuthorityCalibration.Load(args[3]) : []);

        var staged = Path.Combine(Path.GetDirectoryName(output)!, $".{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew))
                AuthorityReport.Write(stream, run, graph, matches, token);
            token.ThrowIfCancellationRequested();
            File.Move(staged, output, overwrite: false);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
