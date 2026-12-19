using System.Globalization;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Graph;

namespace PageRank_Crawler.Commands;

internal static class GraphRetentionCommand
{
    internal static RetentionRequest Parse(Neo4jConfig config, string[] args)
    {
        if (!config.Enabled)
            throw new InvalidOperationException("Enable Neo4j storage before planning retention.");
        if (args.Length < 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var origin) ||
            origin.Scheme is not ("https" or "http") || string.IsNullOrEmpty(origin.Host) ||
            args[0] != origin.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped))
            throw new ArgumentException("Supply the exact HTTP(S) origin stored in CrawlRun.Site, without a trailing slash.");
        if (string.IsNullOrWhiteSpace(args[1]) || args[1].Any(char.IsControl) || args[1].StartsWith("--") ||
            args[1] != config.Environment.Trim())
            throw new ArgumentException("Supply the exact configured Neo4j environment.");

        string? approval = null;
        int? keep = null;
        for (var i = 2; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) throw new ArgumentException("Retention option needs a value.");
            var value = args[i + 1];
            switch (args[i])
            {
                case "--keep" when keep == null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n):
                    keep = n;
                    break;
                case "--apply" when approval == null && value.Length == 64 && value.All(char.IsAsciiHexDigitUpper):
                    approval = value;
                    break;
                default:
                    throw new ArgumentException("Invalid or repeated option. Use --keep <N> or --apply <preview-hash>.");
            }
        }

        keep ??= config.KeepCompleted;
        if (keep is null or <= 0) throw new ArgumentException("Set --keep or Neo4j:KeepCompleted to a positive integer.");
        return new(args[0], args[1], keep.Value, approval);
    }

    public static async Task RunAsync(Neo4jConfig config, string[] args, CancellationToken token)
    {
        var request = Parse(config, args);
        var plan = await GraphRetention.ExecuteAsync(config, request, token);
        var applied = request.Approval != null;
        Console.WriteLine($"{(applied ? "Applied" : "Preview")} {request.Site} {request.Environment} keep {request.Keep}");
        foreach (var run in plan.History)
        {
            var action = plan.Expired.Contains(run.RunId) ? (applied ? "Deleted" : "Delete") : "Keep";
            Console.WriteLine($"{action} {run.RunId} {run.CrawledAt}");
        }
        Console.WriteLine($"Expired runs {plan.Expired.Count}, nodes {plan.Nodes.Count}, relationships {plan.Edges.Count}");
        if (!applied && plan.Expired.Count > 0) Console.WriteLine($"Review before using --apply {plan.Hash}");
    }
}
