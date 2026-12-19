using Neo4j.Driver;

namespace PageRank_Crawler.Graph;

// Mirror Neo4jGraphStore's write shapes. Extensions must opt in explicitly.
// Keep the native Bolt types until validation, especially for datetime().
internal sealed class RetentionSchema(Dictionary<string, CompletedRun> expired)
{
    private readonly HashSet<(string RunId, string Label, string Key)> identities = [];

    internal static CompletedRun Marker(long id, IReadOnlyDictionary<string, object> props, RetentionRequest request)
    {
        if (props.GetValueOrDefault("RunId") is not string runId ||
            props.GetValueOrDefault("CrawledAt") is not string crawledAt ||
            !Equals(props.GetValueOrDefault("Site"), request.Site) ||
            !Equals(props.GetValueOrDefault("Environment"), request.Environment) ||
            props.GetValueOrDefault("Status") is not "Complete" ||
            props.GetValueOrDefault("RawSource") is not ("Local" or "Neo4j") ||
            props.GetValueOrDefault("IndexableSource") is not ("Local" or "Neo4j") ||
            props.GetValueOrDefault("Communities") is not ("Indexable" or "Preview" or "NoEdges" or "Unavailable") ||
            (props.TryGetValue("SearchUpdatedAt", out var updated) && updated is not ZonedDateTime) ||
            props.Count != (updated == null ? 8 : 9))
            throw new InvalidDataException("Unconfirmed completion marker in retention scope.");
        return new(id, runId, crawledAt, updated?.ToString(),
            (string)props["RawSource"], (string)props["IndexableSource"], (string)props["Communities"]);
    }

    internal bool AcceptNode(string label, long id, SortedDictionary<string, object> props, RetentionRequest request)
    {
        if (props.GetValueOrDefault("RunId") is not string runId || !expired.TryGetValue(runId, out var run))
            return false;
        if (label == "CrawlRun")
        {
            if (Marker(id, props, request) != run) return false;
            if (run.SearchUpdatedAt != null) props["SearchUpdatedAt"] = run.SearchUpdatedAt;
            return true;
        }

        var field = label switch { "Keyword" => "Keyword", "Query" => "Text", _ => "Url" };
        if (props.GetValueOrDefault(field) is not string key || string.IsNullOrWhiteSpace(key) ||
            !identities.Add((runId, label, key)))
            return false;
        return label switch
        {
            "Page" => Page(props, run.SearchUpdatedAt != null),
            "External" or "Keyword" => props.Count == 2,
            "Query" => props.Count == 2 && run.SearchUpdatedAt != null,
            _ => false
        };
    }

    private static bool Integer(object value) => value is long and >= int.MinValue and <= int.MaxValue;
    private static bool Number(object value) => value is long || value is double d && double.IsFinite(d);
    private static bool Text(object value) => value is string;
    private static bool Boolean(object value) => value is bool;

    private static Dictionary<string, Func<object, bool>> Fields(params (Func<object, bool> Check, string Keys)[] groups) =>
        groups.SelectMany(g => g.Keys.Split(' ').Select(key => (key, g.Check))).ToDictionary(x => x.key, x => x.Check);

    private static readonly Dictionary<string, Func<object, bool>> Capture = Fields(
        (Text, "FinalUrl IndexableReason IndexableTarget Title MetaDescription H1 Canonical MetaRobots XRobotsTag JsonLdTypes Error"),
        (Boolean, "InSitemap RobotsAllowed Indexable Editorial EditorialSource"),
        (Integer, "StatusCode Depth ClickDepth InboundLinks OutboundLinks WordCount RawWordCount RenderedOnlyLinks"),
        (v => v is long, "JsHeapUsedSize JsHeapTotalSize Nodes JsEventListeners"),
        (Number, "PageRank IndexablePageRank LayoutDuration ScriptDuration TaskDuration"),
        (v => v is true, "Captured"));

    private static readonly Dictionary<string, Func<object, bool>> Search = Fields(
        (Text, "LastObservedImpressionDate CoverageState IndexVerdict GoogleCanonical LastCrawlTime InspectedAt GoogleCrawledAs GooglePageFetchState"),
        (Boolean, "HasSearchPerformanceRow"),
        (Number, "Clicks Impressions Ctr AvgPosition"));

    private static bool Page(IReadOnlyDictionary<string, object> props, bool refreshed)
    {
        // MERGE may create a URL-only placeholder. Capture columns occur together,
        // whereas Search Console can set a sparse subset on either kind of page.
        var captured = props.ContainsKey("Captured");
        if (captured && !Capture.Keys.All(props.ContainsKey)) return false;
        foreach (var (key, value) in props)
        {
            if (key is "RunId" or "Url") continue;
            if (captured && key == "Community" && value is long) continue;
            if (captured && Capture.TryGetValue(key, out var check) && check(value)) continue;
            if (refreshed && Search.TryGetValue(key, out check) && check(value)) continue;
            return false;
        }
        return true;
    }

    private static readonly Dictionary<string, Func<object, bool>> Placement = Fields(
        (Text, "AnchorText Region"), (Integer, "Count"), (Boolean, "Nofollow InRawHtml"), (Number, "Weight"));
    private static readonly Dictionary<string, Func<object, bool>> Hit = Fields(
        (Text, "Url Keyword"), (Integer, "TitleHits H1Hits HeadingHits UrlHits MetaHits ImgAltHits BodyCount AnchorHits Score"));
    private static readonly Dictionary<string, Func<object, bool>> Rank = Fields((Number, "Clicks Impressions Ctr Position"));

    internal static bool Edge(IRecord row, IReadOnlyDictionary<string, object> props)
    {
        bool Matches(Dictionary<string, Func<object, bool>> fields, int extra = 0) =>
            props.Count == fields.Count + extra && fields.All(f => props.TryGetValue(f.Key, out var value) && f.Value(value));

        return (row["src"], row["kind"], row["dst"]) switch
        {
            ("Page", "LINKS", "Page" or "External") => props.TryGetValue("RankWeight", out var rankWeight)
                ? Matches(Placement, 1) && props["Nofollow"] is false && Number(rankWeight) && Convert.ToDouble(rankWeight) > 0
                : Matches(Placement),
            ("Page", "REDIRECTS_TO", "Page") => props.Count == 1 && props.TryGetValue("StatusCode", out var status) && Integer(status),
            ("Page", "CANONICAL_TO", "Page") => props.Count == 0 && row["canonical"] is true,
            ("Page", "TARGETS", "Keyword") => Matches(Hit) &&
                Equals(props["Url"], row["url"]) && Equals(props["Keyword"], row["keyword"]),
            ("Query", "RANKS", "Page") => Matches(Rank),
            _ => false
        };
    }
}
