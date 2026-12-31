using System.Text.Json;
using System.Text.Json.Nodes;
using PageRank_Crawler.Crawling;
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
        WriteEvidenceSidecars(snapshot, runDirectory);
        var snapshotPath = Path.Combine(runDirectory, "snapshot.json");
        var hostDirectory = Directory.GetParent(runDirectory)?.FullName ?? runDirectory;
        var latest = Path.Combine(hostDirectory, "latest.json");
        var suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(snapshotPath + suffix))
                await JsonSerializer.SerializeAsync(stream, CompactForDisk(snapshot), JsonOptions, cancellationToken).ConfigureAwait(false);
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

    public static RunSnapshot Load(string path, bool hydrateEvidence = true)
    {
        using var stream = File.OpenRead(path);
        var snapshot = JsonSerializer.Deserialize<RunSnapshot>(stream, JsonOptions) ?? throw new InvalidDataException($"Could not read {path}");
        if (hydrateEvidence)
            Hydrate(snapshot, EvidenceDirectory(path));
        return snapshot;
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

    private static void WriteEvidenceSidecars(RunSnapshot snapshot, string runDirectory)
    {
        foreach (var page in snapshot.Pages)
        {
            if (page.Document == null && page.Study.Count == 0)
                continue;
            PageSpillStore.Write(runDirectory, page);
        }
    }

    private static JsonNode CompactForDisk(RunSnapshot snapshot)
    {
        var node = JsonSerializer.SerializeToNode(snapshot, JsonOptions)
            ?? throw new InvalidDataException("Could not serialize the snapshot.");
        if (node["pages"] is not JsonArray pages)
            return node;

        foreach (var page in pages)
        {
            if (page is not JsonObject obj)
                continue;
            if (obj["document"] != null || obj["study"] is JsonArray { Count: > 0 })
            {
                obj.Remove("document");
                obj["study"] = new JsonArray();
            }
        }

        return node;
    }

    private static void Hydrate(RunSnapshot snapshot, string runDirectory)
    {
        if (!Directory.Exists(PageSpillStore.PagesDirectory(runDirectory)))
            return;

        foreach (var page in snapshot.Pages)
        {
            if (page.Document != null)
                continue;

            var sidecar = PageSpillStore.TryLoadSnapshotPage(runDirectory, page.Url)
                ?? LoadCrawlSidecar(runDirectory, page.Url);
            if (sidecar == null)
                continue;

            page.Document = sidecar.Document;
            if (page.Study.Count == 0 && sidecar.Study.Count > 0)
                page.Study = sidecar.Study;
        }
    }

    private static SnapshotPage? LoadCrawlSidecar(string runDirectory, string url)
    {
        var crawlPage = PageSpillStore.TryLoadPage(runDirectory, url);
        if (crawlPage == null)
            return null;

        return new SnapshotPage
        {
            Url = crawlPage.Url,
            Document = crawlPage.Document,
            Study = crawlPage.Study
        };
    }

    private static string EvidenceDirectory(string snapshotPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(snapshotPath)) ?? "";
        if (Directory.Exists(PageSpillStore.PagesDirectory(directory)))
            return directory;

        if (!string.Equals(Path.GetFileName(snapshotPath), "latest.json", StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(directory))
            return directory;

        var newest = Directory.GetDirectories(directory)
            .Where(run => File.Exists(Path.Combine(run, "snapshot.json")))
            .OrderBy(run => Path.GetFileName(run), StringComparer.Ordinal)
            .LastOrDefault();
        return newest ?? directory;
    }
}
