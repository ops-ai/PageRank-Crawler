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

    public static async Task SaveAsync(RunSnapshot snapshot, string runDirectory, CancellationToken cancellationToken, bool updateLatest = true)
    {
        Directory.CreateDirectory(runDirectory);
        var snapshotPath = Path.Combine(runDirectory, "snapshot.json");
        var hostDirectory = Directory.GetParent(runDirectory)?.FullName ?? runDirectory;
        var latest = Path.Combine(hostDirectory, "latest.json");
        var suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(snapshotPath + suffix))
                await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (updateLatest) File.Copy(snapshotPath + suffix, latest + suffix);
            File.Move(snapshotPath + suffix, snapshotPath, true);
            if (updateLatest) File.Move(latest + suffix, latest, true);
        }
        finally
        {
            File.Delete(snapshotPath + suffix);
            File.Delete(latest + suffix);
        }
    }

    public static RunSnapshot Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<RunSnapshot>(stream, JsonOptions) ?? throw new InvalidDataException($"Could not read {path}");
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
