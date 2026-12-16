namespace PageRank_Crawler.Visibility;

public sealed record VisibilityCheck(
    int Id,
    string Name,
    string Surface,
    string Baseline,
    string PriorEvidence,
    string Citation,
    string Limit
);

public sealed record VisibilityFinding(
    int Check,
    string Surface,
    string Subject,
    DateTimeOffset ObservedAt,
    string Outcome,
    string Source,
    string Evidence,
    string Limit,
    string Citation
);

public sealed class VisibilityReport
{
    public List<VisibilityFinding> Findings { get; set; } = [];
    public List<string> StoreUrls { get; set; } = [];

    internal void Add(
        int id,
        string subject,
        DateTimeOffset at,
        string outcome,
        string source,
        string evidence
    )
    {
        var c = Catalog[id - 1];
        Findings.Add(
            new(id, c.Surface, subject, at, outcome, source, evidence, c.Limit, c.Citation)
        );
    }

    internal const string Missing = "missing input",
        Context = "context only",
        Discrepancy = "observed discrepancy",
        Confirmed = "confirmed platform status",
        Inapplicable = "inapplicable";
    internal static readonly VisibilityCheck[] Catalog =
    [
        new(
            1,
            "Closed at search time",
            "Business Profile and Maps",
            "partial",
            "publisher hours, owner timezone",
            "https://searchengineland.com/google-local-search-ranking-algorithm-strengthens-openness-signal-435834",
            "Local openness is query-dependent; ranking weight unavailable."
        ),
        new(
            2,
            "Temporary closure",
            "Business Profile and Maps",
            "missing",
            "no approved closure/profile join",
            "https://support.google.com/business/answer/15300196",
            "Broad local queries; position change unavailable."
        ),
        new(
            3,
            "Duplicate profile suppression",
            "Business Profile and Maps",
            "missing",
            "no confirmed profile identity join",
            "https://support.google.com/business/answer/12756178",
            "Candidates require owner confirmation."
        ),
        new(
            4,
            "Incomplete profile reduces local matching",
            "Business Profile and Maps",
            "partial",
            "publisher address, phone and hours",
            "https://support.google.com/business/answer/7091",
            "Searcher distance and relevance score unavailable."
        ),
        new(
            5,
            "Weaker review prominence",
            "Business Profile and Maps",
            "missing",
            "no comparable profile review observations",
            "https://support.google.com/business/answer/7091",
            "Comparable observations only; no penalty inference."
        ),
        new(
            6,
            "Fake-engagement restrictions",
            "Business Profile and Maps",
            "missing",
            "no restriction notices",
            "https://support.google.com/business/answer/14114287",
            "A count change cannot establish enforcement."
        ),
        new(
            7,
            "Account-level Business Profile suspension",
            "Business Profile and Maps",
            "missing",
            "no account event membership",
            "https://support.google.com/business/answer/13762416",
            "Only explicit account-level owner events establish suspension."
        ),
        new(
            8,
            "A section can lose the benefit of site-wide signals",
            "Organic Search",
            "partial",
            "GSC page, query and separate device aggregates",
            "https://developers.google.com/search/blog/2024/11/site-reputation-abuse",
            "Search Console samples cannot establish Google's section boundaries or cause."
        ),
        new(
            9,
            "Stale answers on freshness-sensitive queries",
            "Organic Search",
            "partial",
            "publisher dates without campaign authority",
            "https://developers.google.com/search/docs/ranking/ranking-systems-guide#freshness",
            "Only dated, owner-scoped campaigns or holiday facts apply."
        ),
        new(
            10,
            "Site diversity can limit additional top listings",
            "Organic Search",
            "partial",
            "GSC query/page pairs",
            "https://developers.google.com/search/docs/ranking/ranking-systems-guide#site-diversity",
            "Results vary by search context; no cause or doorway inference."
        ),
        new(
            11,
            "Primary content missing on mobile",
            "Indexing and discovery",
            "partial",
            "desktop navigation and mobile text",
            "https://developers.google.com/search/docs/crawling-indexing/mobile/mobile-sites-mobile-first-indexing",
            "No-interaction rendered DOM; Google indexing decisions unavailable."
        ),
        new(
            12,
            "Locale-dependent content can go undiscovered",
            "Indexing and discovery",
            "partial",
            "hreflang and rendered anchors",
            "https://developers.google.com/search/docs/specialty/international/locale-adaptive-pages",
            "Observed paths and requests only; Google's crawl coverage unavailable."
        ),
        new(
            13,
            "Self-serving review markup is ineligible for organic review stars",
            "Search feature eligibility",
            "partial",
            "publisher review/organization graph",
            "https://developers.google.com/search/docs/appearance/structured-data/review-snippet",
            "Organic review stars only; Maps and testimonials are separate."
        ),
        new(
            14,
            "An incidental video can be ineligible for video indexing",
            "Search feature eligibility",
            "partial",
            "media element observations",
            "https://developers.google.com/search/docs/appearance/video",
            "Only owner video-indexing evidence establishes Google's decision."
        ),
        new(
            15,
            "Exceptionally poor merchant experience (2010)",
            "Historical announcement",
            "reference only",
            "no historical reference",
            "https://googleblog.blogspot.com/2010/12/being-bad-to-your-customers-is-bad-for.html",
            "2010 announcement; detector inputs and current use unavailable."
        ),
        new(
            16,
            "User-blocked sites (2011)",
            "Historical announcement",
            "reference only",
            "no historical reference",
            "https://developers.google.com/search/blog/2011/04/high-quality-sites-algorithm-goes",
            "2011 announcement; individual blocking data and current use unavailable."
        ),
        new(
            17,
            "Parked-domain classifier (2011)",
            "Historical announcement",
            "partial",
            "redirects and final URL",
            "https://search.googleblog.com/2011/12/search-quality-highlights-new-monthly.html",
            "2011 announcement; only current destination mismatch is observable."
        ),
        new(
            18,
            "Ads crowding primary content out of the first screen (2012)",
            "Historical announcement",
            "partial",
            "viewport geometry, screenshots and overlays",
            "https://developers.google.com/search/blog/2012/01/page-layout-algorithm-improvement",
            "2012 announcement; no public reproducible ranking threshold."
        ),
    ];
}
