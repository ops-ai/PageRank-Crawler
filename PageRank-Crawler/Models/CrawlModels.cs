namespace PageRank_Crawler.Models;

public sealed class RedirectHop
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public int StatusCode { get; set; }
}

public sealed record LinkPlacement(string Region, bool Nofollow, string AnchorText, int Count, double Weight);

public sealed class SnapshotLink
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public bool External { get; set; }

    public bool Nofollow { get; set; }

    public string Region { get; set; } = "";

    public string AnchorText { get; set; } = "";

    public bool InRawHtml { get; set; }

    public int Count { get; set; } = 1;

    public double Weight { get; set; } = 1;

    // Only ambiguous edges need the breakdown. Older snapshots contain just the aggregate.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<LinkPlacement>? Placements { get; set; }

    public IEnumerable<SnapshotLink> ByRegion()
    {
        if (Placements is not { Count: > 0 })
        {
            yield return this;
            yield break;
        }

        foreach (var part in Placements)
            yield return new SnapshotLink
            {
                From = From, To = To, External = External, InRawHtml = InRawHtml,
                Region = part.Region, Nofollow = part.Nofollow, AnchorText = part.AnchorText,
                Count = part.Count, Weight = part.Weight
            };
    }
}

public sealed class PageSnapshot
{
    public List<Visibility.VisibilityRender> VisibilityRenders { get; set; } = [];
    public List<Evidence.EvidenceRecord> Study { get; set; } = [];

    public RobotsDecision? RobotsDecision { get; set; }
    public DeviceNavigation? Navigation { get; set; }
    public HttpObservation? Http { get; set; }

    public DocumentCapture? Document { get; set; }

    public string Url { get; set; } = "";

    public string FinalUrl { get; set; } = "";

    public int StatusCode { get; set; }

    public int Depth { get; set; }

    public bool InSitemap { get; set; }

    public bool RobotsAllowed { get; set; } = true;

    public string Title { get; set; } = "";

    public string RawTitle { get; set; } = "";

    public bool TitleDiffers { get; set; }

    public string MetaDescription { get; set; } = "";

    public string H1 { get; set; } = "";

    public List<string> Headings { get; set; } = [];

    public string Canonical { get; set; } = "";

    public string RawCanonical { get; set; } = "";

    public bool CanonicalDiffers { get; set; }

    public string MetaRobots { get; set; } = "";

    public string RawMetaRobots { get; set; } = "";

    public bool MetaRobotsDiffers { get; set; }

    public string XRobotsTag { get; set; } = "";

    public int WordCount { get; set; }

    public int RawWordCount { get; set; }

    public bool? LinkExtractionLimitReached { get; set; }

    public int RenderedOnlyLinks { get; set; }

    public string RenderedOnlyLinkSample { get; set; } = "";

    public List<string> JsonLdTypes { get; set; } = [];

    public string VisibleText { get; set; } = "";

    public List<string> ImgAlts { get; set; } = [];

    public List<RedirectHop> Redirects { get; set; } = [];

    public List<SnapshotLink> Links { get; set; } = [];

    public double LayoutDuration { get; set; }

    public double ScriptDuration { get; set; }

    public double TaskDuration { get; set; }

    public long JsHeapUsedSize { get; set; }

    public long JsHeapTotalSize { get; set; }

    public long Nodes { get; set; }

    public long JsEventListeners { get; set; }

    public string Error { get; set; } = "";
}

public sealed class PatternStat
{
    public string Pattern { get; set; } = "";

    public int Discovered { get; set; }

    public int Crawled { get; set; }
}

public sealed class CrawlResult
{
    public string StartUrl { get; set; } = "";

    public string Host { get; set; } = "";

    public DateTimeOffset CrawledAt { get; set; }

    public string RunDirectory { get; set; } = "";

    public List<PageSnapshot> Pages { get; set; } = [];

    public List<PatternStat> Patterns { get; set; } = [];
}

public sealed class KeywordHit
{
    public string Url { get; set; } = "";

    public string Keyword { get; set; } = "";

    public int TitleHits { get; set; }

    public int H1Hits { get; set; }

    public int HeadingHits { get; set; }

    public int UrlHits { get; set; }

    public int MetaHits { get; set; }

    public int ImgAltHits { get; set; }

    public int BodyCount { get; set; }

    public int AnchorHits { get; set; }

    public int Score { get; set; }

    public void RecalculateScore()
    {
        Score = TitleHits * 10
            + H1Hits * 8
            + UrlHits * 6
            + MetaHits * 5
            + HeadingHits * 4
            + ImgAltHits * 3
            + Math.Min(AnchorHits, 10) * 3
            + Math.Min(BodyCount, 20);
    }
}

public sealed class Issue
{
    public string Code { get; set; } = "";

    public string Url { get; set; } = "";

    public string Detail { get; set; } = "";

    public double Priority { get; set; }
}

public sealed class NearDuplicate
{
    public string Url { get; set; } = "";

    public string OtherUrl { get; set; } = "";

    public int Distance { get; set; }

    public string Title { get; set; } = "";
}

public sealed class LinkSuggestion
{
    public string FromUrl { get; set; } = "";

    public string ToUrl { get; set; } = "";

    public string Keyword { get; set; } = "";

    public string Reason { get; set; } = "";
}

public sealed class GscQueryRow
{
    public string Query { get; set; } = "";

    public string Page { get; set; } = "";

    public double Clicks { get; set; }

    public double Impressions { get; set; }

    public double Ctr { get; set; }

    public double Position { get; set; }
}

public sealed class GscHostTotal
{
    public string Host { get; set; } = "";

    public int Urls { get; set; }

    public double Clicks { get; set; }

    public double Impressions { get; set; }
}

public sealed class GscCsvExport
{
    // Null means absent. Zero means supplied without data rows.
    public Dictionary<string, int?> FileRows { get; set; } = [];
    public List<KeyValuePair<string, string>> Filters { get; set; } = [];

    public string? Filter(string name) =>
        Filters.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
}

public sealed class GscSummary
{
    public GscCsvExport? Csv { get; set; }

    public bool? PropertyTotalsObserved { get; set; }

    public string Source { get; set; } = "";

    public string StartDate { get; set; } = "";

    public string EndDate { get; set; } = "";

    public string PreviousStartDate { get; set; } = "";
    public string PreviousEndDate { get; set; } = "";
    public List<string> QueryWarnings { get; set; } = [];

    public double Clicks { get; set; }

    public double Impressions { get; set; }

    public int PageRows { get; set; }

    public int QueryRows { get; set; }

    public bool HasInspections { get; set; }

    public bool QueriesHavePages { get; set; }

    public List<GscHostTotal> OtherHosts { get; set; } = [];
}

public sealed class SnapshotPage
{
    public List<Visibility.VisibilityRender> VisibilityRenders { get; set; } = [];
    public List<Evidence.EvidenceRecord> Study { get; set; } = [];

    public PageDiagnostics? Diagnostics { get; set; }

    public RobotsDecision? RobotsDecision { get; set; }
    public DeviceNavigation? Navigation { get; set; }
    public HttpObservation? Http { get; set; }

    public DocumentCapture? Document { get; set; }

    public string Url { get; set; } = "";

    public string FinalUrl { get; set; } = "";

    public int StatusCode { get; set; }

    public int Depth { get; set; }

    public int ClickDepth { get; set; } = -1;

    public bool InSitemap { get; set; }

    public bool RobotsAllowed { get; set; } = true;

    public bool Indexable { get; set; }

    public string IndexableReason { get; set; } = "";

    public string IndexableTarget { get; set; } = "";

    public double PageRank { get; set; }

    public double IndexablePageRank { get; set; }

    // Older snapshots have no source. Never infer the engine from the score magnitude.
    public string? PageRankSource { get; set; }

    public string? IndexablePageRankSource { get; set; }

    // The graph has a positive base score. Zero is the legacy default when no score was saved.
    internal bool HasIndexablePageRank => !GscOnly && Indexable && IndexablePageRank > 0 && double.IsFinite(IndexablePageRank);

    public int InboundLinks { get; set; }

    public int OutboundLinks { get; set; }

    public string Title { get; set; } = "";

    public string RawTitle { get; set; } = "";

    public bool TitleDiffers { get; set; }

    public string MetaDescription { get; set; } = "";

    public string H1 { get; set; } = "";

    public string Canonical { get; set; } = "";

    public string RawCanonical { get; set; } = "";

    public bool CanonicalDiffers { get; set; }

    public string MetaRobots { get; set; } = "";

    public string RawMetaRobots { get; set; } = "";

    public bool MetaRobotsDiffers { get; set; }

    public string XRobotsTag { get; set; } = "";

    public int WordCount { get; set; }

    public int RawWordCount { get; set; }

    public bool? LinkExtractionLimitReached { get; set; }

    public int RenderedOnlyLinks { get; set; }

    public string RenderedOnlyLinkSample { get; set; } = "";

    public string JsonLdTypes { get; set; } = "";

    public List<RedirectHop> Redirects { get; set; } = [];

    public double LayoutDuration { get; set; }

    public double ScriptDuration { get; set; }

    public double TaskDuration { get; set; }

    public long JsHeapUsedSize { get; set; }

    public long JsHeapTotalSize { get; set; }

    public long Nodes { get; set; }

    public long JsEventListeners { get; set; }

    public string Error { get; set; } = "";

    public double Clicks { get; set; }

    public double Impressions { get; set; }

    public double Ctr { get; set; }

    public double AvgPosition { get; set; }

    public string CoverageState { get; set; } = "";

    public string IndexVerdict { get; set; } = "";

    public string GoogleCanonical { get; set; } = "";

    public DateTimeOffset? InspectedAt { get; set; }
    public string? GoogleCrawledAs { get; set; }
    public string? GooglePageFetchState { get; set; }
    public bool? HasSearchPerformanceRow { get; set; }
    public string? LastObservedImpressionDate { get; set; }

    public string LastCrawlTime { get; set; } = "";

    public string SimHash { get; set; } = "";

    /// <summary>True for a URL that came from Search Console and that the crawl never reached.</summary>
    public bool GscOnly { get; set; }
}

public sealed class RunSnapshot
{
    public string? GraphRunId { get; set; }
    public string? GraphEnvironment { get; set; }
    public string? GraphStatus { get; set; }
    public string? GdsEditorialLouvainStatus { get; set; }
    public Dictionary<string, long>? GdsEditorialLouvain { get; set; }

    public Visibility.VisibilityReport? Visibility { get; set; }
    public Imports.ImportEvidence? OptionalImports { get; set; }
    public string? PhaseTwoVersion { get; set; }
    public Evidence.PhaseTwoOptions? PhaseTwoOptions { get; set; }
    public List<Evidence.EvidenceRecord> Study { get; set; } = [];

    public string? EvidenceVersion { get; set; }
    public CrawlLimits? Limits { get; set; }
    public List<SearchBreakdown> SearchBreakdowns { get; set; } = [];
    public List<ImageReference> ImageReferences { get; set; } = [];
    public List<QueryCoverage> QueryCoverage { get; set; } = [];
    public List<TitleMatchSummary> TitleMatch { get; set; } = [];

    public string Host { get; set; } = "";

    public string StartUrl { get; set; } = "";

    public DateTimeOffset CrawledAt { get; set; }

    public bool GscImported { get; set; }

    public GscSummary? Gsc { get; set; }

    public List<SnapshotPage> Pages { get; set; } = [];

    public List<SnapshotLink> Links { get; set; } = [];

    public List<Issue> Issues { get; set; } = [];

    public List<string> Keywords { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<Reporting.NeighborhoodArea>? DiscoveredAreas { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal Reporting.NeighborhoodInputs.Inventory? GeographyOverrides { get; set; }
    public string GeographySource { get; set; } = "";
    public double? DiscoveryRadiusMiles { get; set; }
    public int? LocationsPerArea { get; set; }
    public List<KeywordHit> KeywordHits { get; set; } = [];

    public List<PatternStat> Patterns { get; set; } = [];

    public List<NearDuplicate> Duplicates { get; set; } = [];

    public List<LinkSuggestion> Suggestions { get; set; } = [];

    public List<GscQueryRow> Queries { get; set; } = [];

    // API-only. Property rows have no page. Never sum paired page impressions to estimate these.
    public List<GscQueryRow> PropertyQueries { get; set; } = [];
    public List<GscQueryRow> PreviousPropertyQueries { get; set; } = [];
    public List<GscQueryRow> PreviousQueries { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public string? EvidenceDirectory { get; set; }
}
