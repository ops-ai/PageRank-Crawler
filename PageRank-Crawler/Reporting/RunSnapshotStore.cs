using System.Text.Json;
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
        snapshot.EvidenceDirectory = EvidenceDirectory(path);
        if (hydrateEvidence)
            Hydrate(snapshot, snapshot.EvidenceDirectory);
        return snapshot;
    }

    public static SnapshotPage? LoadPageEvidence(string runDirectory, string url)
        => PageSpillStore.TryLoadEvidence(runDirectory, url);

    public static RunSnapshot WithoutEvidence(RunSnapshot snapshot) => CompactForDisk(snapshot);

    public static void Hydrate(RunSnapshot snapshot, string runDirectory)
    {
        if (!Directory.Exists(PageSpillStore.PagesDirectory(runDirectory)))
            return;

        foreach (var page in snapshot.Pages)
        {
            if (page.Document != null)
                continue;

            var sidecar = PageSpillStore.TryLoadEvidence(runDirectory, page.Url);
            if (sidecar == null)
                continue;

            page.Document = sidecar.Document;
            if (page.Study.Count == 0 && sidecar.Study.Count > 0)
                page.Study = sidecar.Study;
        }
    }

    public static string EvidenceDirectory(string snapshotPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(snapshotPath)) ?? "";
        if (Directory.Exists(PageSpillStore.PagesDirectory(directory)))
            return directory;

        if (!string.Equals(Path.GetFileName(snapshotPath), "latest.json", StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(directory))
            return directory;

        var runs = Directory.GetDirectories(directory)
            .Where(run => File.Exists(Path.Combine(run, "snapshot.json")))
            .OrderBy(run => Path.GetFileName(run), StringComparer.Ordinal)
            .ToArray();
        if (TryReadIdentity(snapshotPath, out var startUrl, out var crawledAt))
        {
            foreach (var run in runs.Reverse())
            {
                if (TryReadIdentity(Path.Combine(run, "snapshot.json"), out var runStart, out var runCrawled)
                    && runCrawled == crawledAt
                    && string.Equals(runStart, startUrl, StringComparison.Ordinal))
                    return run;
            }
        }

        return runs.LastOrDefault() ?? directory;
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

        static string RunStamp(string snapshotPath)
            => Path.GetFileName(Path.GetDirectoryName(snapshotPath)) ?? snapshotPath;
    }

    private static void WriteEvidenceSidecars(RunSnapshot snapshot, string runDirectory)
    {
        foreach (var page in snapshot.Pages)
        {
            if (page.Document != null || page.Study.Count > 0)
            {
                PageSpillStore.Write(runDirectory, page);
                continue;
            }

            var existing = PageSpillStore.TryLoadEvidence(runDirectory, page.Url);
            if (existing?.Document == null && existing?.Study.Count is not > 0)
                continue;

            PageSpillStore.Write(runDirectory, MergeSidecar(page, existing));
        }
    }

    private static SnapshotPage MergeSidecar(SnapshotPage page, SnapshotPage evidence)
    {
        return new SnapshotPage
        {
            Url = page.Url,
            FinalUrl = page.FinalUrl,
            StatusCode = page.StatusCode,
            Depth = page.Depth,
            ClickDepth = page.ClickDepth,
            InSitemap = page.InSitemap,
            RobotsAllowed = page.RobotsAllowed,
            Indexable = page.Indexable,
            IndexableReason = page.IndexableReason,
            IndexableTarget = page.IndexableTarget,
            PageRank = page.PageRank,
            IndexablePageRank = page.IndexablePageRank,
            PageRankSource = page.PageRankSource,
            IndexablePageRankSource = page.IndexablePageRankSource,
            InboundLinks = page.InboundLinks,
            OutboundLinks = page.OutboundLinks,
            Title = page.Title,
            RawTitle = page.RawTitle,
            TitleDiffers = page.TitleDiffers,
            MetaDescription = page.MetaDescription,
            H1 = page.H1,
            Canonical = page.Canonical,
            RawCanonical = page.RawCanonical,
            CanonicalDiffers = page.CanonicalDiffers,
            MetaRobots = page.MetaRobots,
            RawMetaRobots = page.RawMetaRobots,
            MetaRobotsDiffers = page.MetaRobotsDiffers,
            XRobotsTag = page.XRobotsTag,
            WordCount = page.WordCount,
            RawWordCount = page.RawWordCount,
            LinkExtractionLimitReached = page.LinkExtractionLimitReached,
            RenderedOnlyLinks = page.RenderedOnlyLinks,
            RenderedOnlyLinkSample = page.RenderedOnlyLinkSample,
            JsonLdTypes = page.JsonLdTypes,
            Redirects = page.Redirects,
            LayoutDuration = page.LayoutDuration,
            ScriptDuration = page.ScriptDuration,
            TaskDuration = page.TaskDuration,
            JsHeapUsedSize = page.JsHeapUsedSize,
            JsHeapTotalSize = page.JsHeapTotalSize,
            Nodes = page.Nodes,
            JsEventListeners = page.JsEventListeners,
            Error = page.Error,
            Clicks = page.Clicks,
            Impressions = page.Impressions,
            Ctr = page.Ctr,
            AvgPosition = page.AvgPosition,
            CoverageState = page.CoverageState,
            IndexVerdict = page.IndexVerdict,
            GoogleCanonical = page.GoogleCanonical,
            InspectedAt = page.InspectedAt,
            GoogleCrawledAs = page.GoogleCrawledAs,
            GooglePageFetchState = page.GooglePageFetchState,
            HasSearchPerformanceRow = page.HasSearchPerformanceRow,
            LastObservedImpressionDate = page.LastObservedImpressionDate,
            LastCrawlTime = page.LastCrawlTime,
            SimHash = page.SimHash,
            GscOnly = page.GscOnly,
            Diagnostics = page.Diagnostics,
            VisibilityRenders = page.VisibilityRenders.Count > 0 ? page.VisibilityRenders : evidence.VisibilityRenders,
            Study = evidence.Study,
            RobotsDecision = page.RobotsDecision ?? evidence.RobotsDecision,
            Navigation = page.Navigation ?? evidence.Navigation,
            Http = page.Http ?? evidence.Http,
            Document = evidence.Document
        };
    }

    private static RunSnapshot CompactForDisk(RunSnapshot snapshot)
    {
        return new RunSnapshot
        {
            GraphRunId = snapshot.GraphRunId,
            GraphEnvironment = snapshot.GraphEnvironment,
            GraphStatus = snapshot.GraphStatus,
            GdsEditorialLouvainStatus = snapshot.GdsEditorialLouvainStatus,
            GdsEditorialLouvain = snapshot.GdsEditorialLouvain,
            Visibility = snapshot.Visibility,
            OptionalImports = snapshot.OptionalImports,
            PhaseTwoVersion = snapshot.PhaseTwoVersion,
            PhaseTwoOptions = snapshot.PhaseTwoOptions,
            Study = snapshot.Study,
            EvidenceVersion = snapshot.EvidenceVersion,
            Limits = snapshot.Limits,
            SearchBreakdowns = snapshot.SearchBreakdowns,
            ImageReferences = snapshot.ImageReferences,
            QueryCoverage = snapshot.QueryCoverage,
            TitleMatch = snapshot.TitleMatch,
            Host = snapshot.Host,
            StartUrl = snapshot.StartUrl,
            CrawledAt = snapshot.CrawledAt,
            GscImported = snapshot.GscImported,
            Gsc = snapshot.Gsc,
            Pages = snapshot.Pages.Select(CompactPage).ToList(),
            Links = snapshot.Links,
            Issues = snapshot.Issues,
            Keywords = snapshot.Keywords,
            DiscoveredAreas = snapshot.DiscoveredAreas,
            GeographyOverrides = snapshot.GeographyOverrides,
            GeographySource = snapshot.GeographySource,
            DiscoveryRadiusMiles = snapshot.DiscoveryRadiusMiles,
            LocationsPerArea = snapshot.LocationsPerArea,
            KeywordHits = snapshot.KeywordHits,
            Patterns = snapshot.Patterns,
            Duplicates = snapshot.Duplicates,
            Suggestions = snapshot.Suggestions,
            Queries = snapshot.Queries,
            PropertyQueries = snapshot.PropertyQueries,
            PreviousPropertyQueries = snapshot.PreviousPropertyQueries,
            PreviousQueries = snapshot.PreviousQueries
        };
    }

    private static SnapshotPage CompactPage(SnapshotPage page)
    {
        var compact = MergeSidecar(page, new SnapshotPage());
        compact.Document = null;
        compact.Study = [];
        return compact;
    }

    private static bool TryReadIdentity(string snapshotPath, out string startUrl, out DateTimeOffset crawledAt)
    {
        startUrl = "";
        crawledAt = default;
        try
        {
            using var stream = File.OpenRead(snapshotPath);
            var snapshot = JsonSerializer.Deserialize<RunSnapshot>(stream, JsonOptions);
            if (snapshot == null || snapshot.CrawledAt == default || string.IsNullOrWhiteSpace(snapshot.StartUrl))
                return false;

            startUrl = snapshot.StartUrl;
            crawledAt = snapshot.CrawledAt;
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            return false;
        }
    }
}
