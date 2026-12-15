using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public static class RunSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task SaveAsync(RunSnapshot snapshot, string runDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(runDirectory);
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var snapshotPath = Path.Combine(runDirectory, "snapshot.json");
        await File.WriteAllTextAsync(snapshotPath, json, cancellationToken).ConfigureAwait(false);

        var hostDirectory = Directory.GetParent(runDirectory)?.FullName ?? runDirectory;
        await File.WriteAllTextAsync(Path.Combine(hostDirectory, "latest.json"), json, cancellationToken).ConfigureAwait(false);
    }

    public static RunSnapshot Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<RunSnapshot>(json, JsonOptions) ?? throw new InvalidDataException($"Could not read {path}");
    }

    public static string? Latest(string runsDirectory, string? host)
    {
        var snapshots = List(runsDirectory, host);
        return snapshots.Count == 0 ? null : snapshots[^1];
    }

    public static IReadOnlyList<string> List(string runsDirectory, string? host)
    {
        if (!Directory.Exists(runsDirectory))
            return [];

        IEnumerable<string> hosts = string.IsNullOrWhiteSpace(host)
            ? Directory.GetDirectories(runsDirectory)
            : [Path.Combine(runsDirectory, host)];

        return hosts
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.GetDirectories(directory)
                .Select(run => Path.Combine(run, "snapshot.json"))
                .Where(File.Exists))
            .OrderBy(path => RunStamp(path), StringComparer.Ordinal)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();

        // The run folder is yyyyMMdd-HHmmss. Sorting the whole path would put the host name first,
        // so an old run under z.example would look newer than a run under a.example.
        static string RunStamp(string snapshotPath)
            => Path.GetFileName(Path.GetDirectoryName(snapshotPath)) ?? snapshotPath;
    }
}
