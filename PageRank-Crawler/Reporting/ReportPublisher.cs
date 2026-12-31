using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Models;
using PageRank_Crawler.Configuration;

namespace PageRank_Crawler.Reporting;

internal static class ReportPublisher
{
    // A GSC refresh changes the contents but keeps the original crawl identity.
    // Hash the model, independent of the source file's JSON formatting.
    internal static string Version(RunSnapshot run)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, RunSnapshotStore.WithoutEvidence(run));
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    internal static Task SaveAndPublishAsync(RunSnapshot run, string runsRoot, string runDirectory,
        ReportOptions report, ILogger logger, CancellationToken cancellationToken, string? original = null) =>
        Task.Run(() => Serialized(run, cancellationToken, () =>
        {
            var input = Path.Combine(runDirectory, "snapshot.json");
            var current = Path.GetFullPath($"{run.Host}.xlsx");
            var archive = Path.Combine(runDirectory, $"{run.Host}.xlsx");
            var alias = Path.Combine(runsRoot, run.Host, "latest.json");
            Protect(report.SearchPlan, [input, alias, current, archive]);
            Protect(report.Baseline, [input, alias, current, archive]);
            Protect(report.Inventory, [input, alias]);
            Protect(report.KeywordFile, [input, alias, current, archive]);

            if (original != null)
                CheckVersion(input, original);
            else if (File.Exists(input))
                throw new IOException($"A completed crawl already exists at {input}.");

            var latest = RunSnapshotStore.Latest(runsRoot, run.Host);
            var updateLatest = latest == null || string.CompareOrdinal(
                Path.GetFileName(Path.GetDirectoryName(latest)), Path.GetFileName(runDirectory)) <= 0;
            // The named mutex is thread-affine. Keep the entire commit on this worker.
            RunSnapshotStore.SaveAsync(run, runDirectory, cancellationToken, updateLatest).GetAwaiter().GetResult();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                run.EvidenceDirectory = runDirectory;
                Protect(report.Inventory, [current, archive]);
                var inputs = Geography.Prepare(run, report, false, cancellationToken) with { Search = SearchInputs.Load(report, run) };
                if (report.Mode == LocationMode.Neighborhoods)
                {
                    logger.LogInformation("Neighborhoods: {Discovery}", inputs.DiscoveryNote);
                    RunSnapshotStore.SaveAsync(run, runDirectory, cancellationToken, updateLatest).GetAwaiter().GetResult();
                }
                PublishLocked(run, runsRoot, inputs, updateLatest ? [current, archive] : [archive], cancellationToken);
                if (updateLatest)
                    logger.LogInformation("Wrote {Report} and {Archive}", current, archive);
                else
                    logger.LogInformation("Wrote {Archive}. A newer run is current.", archive);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Workbook publication {Outcome}. Snapshot saved. Replay with report \"{Snapshot}\" \"{Report}\" {Options}",
                    ex is OperationCanceledException ? "cancelled" : "failed", input, archive, report.ReplayFlags);
                throw;
            }
        }), cancellationToken);

    internal static void Replay(string input, string output, ReportOptions report, string configuredRoot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetExtension(output), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .xlsx output path.");
        Protect(input, [output]);
        Protect(report.Baseline, [output]);
        Protect(report.SearchPlan, [output]);
        Protect(report.Inventory, [output]);
        Protect(report.KeywordFile, [output]);
        var run = RunSnapshotStore.Load(input, hydrateEvidence: false);
        // The override belongs to the report, not the saved revision checked at commit.
        var original = report.KeywordFile == null ? null : Version(run);
        if (report.KeywordFile != null)
            run.Keywords = Commands.CrawlCommand.ReadKeywords(report.KeywordFile);
        // A capture can come from a separate runs tree, e.g. an offline review.
        var parent = Directory.GetParent(input);
        var hostDirectory = Path.GetFileName(input) == "latest.json" ? parent : parent?.Parent;
        var root = hostDirectory?.Name.Equals(Host(run), StringComparison.OrdinalIgnoreCase) == true
            ? hostDirectory.Parent?.FullName ?? configuredRoot : configuredRoot;
        var inputs = Geography.Prepare(run, report, true, cancellationToken) with { Search = SearchInputs.Load(report, run) };
        Serialized(run, cancellationToken, () =>
            PublishLocked(run, root, inputs, [output], cancellationToken, configuredRoot, original));
    }

    // Two paths are supplied in current, archive order. Commit the shared path last.
    internal static void Publish(RunSnapshot run, string runsRoot, NeighborhoodInputs inputs,
        IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        Serialized(run, cancellationToken, () => PublishLocked(run, runsRoot, inputs, paths, cancellationToken));

    private static void PublishLocked(RunSnapshot run, string runsRoot, NeighborhoodInputs inputs,
        IReadOnlyList<string> paths, CancellationToken cancellationToken, string? configuredRoot = null,
        string? original = null)
    {
        if (paths.Count is < 1 or > 2)
            throw new ArgumentException("Specify one or two report paths.", nameof(paths));
        foreach (var file in inputs.Search.Demand.SelectMany(sample => sample.Paths))
            Protect(file, paths.ToArray());
        var host = Host(run);
        var current = paths.Count == 2 || host.Length > 0 && SameFile(paths[0], $"{host}.xlsx");
        var archive = Path.GetFullPath(paths[^1]);
        var sibling = Path.Combine(Path.GetDirectoryName(archive)!, "snapshot.json");
        var managedArchive = Path.GetFileName(archive).Equals($"{host}.xlsx", StringComparison.OrdinalIgnoreCase)
            && File.Exists(sibling) && (paths.Count == 2 || !current);
        var version = current || managedArchive ? original ?? Version(run) : "";
        // History adds gap notes for the workbook. Keep retries on the original revision.
        var study = run.Study;
        run.Study = [.. study];
        try
        {
            var history = inputs.Search.Profile == AnalysisProfile.Quick
                ? null : FindingHistory.CompareSaved(run, runsRoot, cancellationToken);
            ExcelReport.WriteCopies(run, paths.Reverse().ToArray(), inputs, history, cancellationToken, Recheck);
        }
        finally
        {
            run.Study = study;
        }

        void Recheck()
        {
            if (managedArchive) CheckVersion(sibling, version);
            if (!current) return;
            CheckLatest(runsRoot);
            if (configuredRoot != null && configuredRoot != runsRoot) CheckLatest(configuredRoot);
        }

        void CheckLatest(string root)
        {
            if (RunSnapshotStore.Latest(root, host) is { } latest && (!managedArchive || latest != sibling))
                CheckVersion(latest, version);
        }
    }

    private static string Host(RunSnapshot run) =>
        run.Host.Length == 0 && Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var uri)
            ? uri.Host : run.Host;

    private static void CheckVersion(string input, string expected)
    {
        if (Version(RunSnapshotStore.Load(input, hydrateEvidence: false)) != expected)
            throw new InvalidOperationException($"A different snapshot is current at {input}. Retry with that snapshot or choose a separate report path.");
    }

    private static void Serialized(RunSnapshot run, CancellationToken token, Action publish)
    {
        var host = Host(run);
        if (host.Length > 0 && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidDataException("Invalid snapshot host.");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host.TrimEnd('.').ToLowerInvariant())));
        using var mutex = new Mutex(false, "PageRank-Crawler-" + key);
        try
        {
            while (!mutex.WaitOne(100)) token.ThrowIfCancellationRequested();
        }
        catch (AbandonedMutexException) { } // This thread now owns the mutex.
        try
        {
            token.ThrowIfCancellationRequested();
            publish();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void Protect(string? input, string[] outputs)
    {
        if (!string.IsNullOrWhiteSpace(input) && outputs.Any(path => SameFile(input, path)))
            throw new ArgumentException($"Choose an output path distinct from {input}.");
    }

    private static bool SameFile(string left, string right) => FileAliases(Path.GetFullPath(left))
        .Intersect(FileAliases(Path.GetFullPath(right)), StringComparer.OrdinalIgnoreCase).Any();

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
