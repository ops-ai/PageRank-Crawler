namespace PageRank_Crawler.Models;

/// <summary>One bounded capture on an actual HTTP request. Missing properties mean unobserved.</summary>
public sealed class HttpObservation
{
    public string Url { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public double? ElapsedMs { get; set; }
    public int? Status { get; set; }
    public string? Version { get; set; }
    public bool? ReceivedHeaders { get; set; }
    public string? MediaType { get; set; }
    public string? Charset { get; set; }
    public bool? TextTruncated { get; set; }
    public long? DeclaredBytes { get; set; }
    public int? DecodedBytesRead { get; set; }
    public bool? BodyTruncated { get; set; }
    public string? BodySha256 { get; set; }
    public int? EncodedBytesRead { get; set; }
    public string? EncodedSha256 { get; set; }
    public string? TlsProtocol { get; set; }
    public string? Alpn { get; set; }
    public string? CipherSuite { get; set; }
    public int? CipherSuiteCode { get; set; }
    public string? PeerCertificateSha256 { get; set; }
    public long? RangeStart { get; set; }
    public long? RangeEnd { get; set; }
    public long? RangeTotal { get; set; }
    public string? RawLocation { get; set; }
    public double? RefreshDelaySeconds { get; set; }
    public string? AuthenticationScheme { get; set; }
    public string? Error { get; set; }
    public int? ConditionalStatus { get; set; }
    public string? ConditionalValidator { get; set; }
    public bool? ConditionalNotModified { get; set; }
    public string? RobotsSource { get; set; }
    public DateTimeOffset? RobotsRetrievedAt { get; set; }
    public bool? AllowedByRobots { get; set; }
    public string? TransportError { get; set; }
    public string? TlsValidationError { get; set; }
    public Dictionary<string, string[]> RequestHeaders { get; set; } = [];
    public Dictionary<string, string[]> ResponseHeaders { get; set; } = [];
}

public sealed class DocumentEvidence
{
    public List<Evidence.EvidenceRecord> Study { get; set; } = [];

    public string? Language { get; set; }
    public string? Charset { get; set; }
    public string? BaseUri { get; set; }
    public string? Direction { get; set; }
    public bool IsAmp { get; set; }
    public List<AnchorSample> Anchors { get; set; } = [];
    public List<ResourceSample> Resources { get; set; } = [];
    public List<SectionSample> Sections { get; set; } = [];
    public List<NamedValue> LanguageSpans { get; set; } = [];
    public List<NamedValue> Regions { get; set; } = [];
    public List<NamedValue> Embedded { get; set; } = [];
    public double? MeanTokenFontPx { get; set; }
    public List<ImageOccurrence> ImageOccurrences { get; set; } = [];
    public List<string> NamedAnchors { get; set; } = [];
    public List<NamedValue> Dates { get; set; } = [];
    public List<NamedValue> LiteralLinks { get; set; } = [];
    public int ElementCount { get; set; }
    public bool? DescriptionCaptureTruncated { get; set; }
    public bool SampleLimitReached { get; set; }
    public List<NamedValue> Metadata { get; set; } = [];
    public List<NamedValue> Alternates { get; set; } = [];
    public List<NamedValue> Headings { get; set; } = [];
    public List<NamedValue> Images { get; set; } = [];
    public List<string> BreadcrumbTargets { get; set; } = [];
}

public sealed record NamedValue(string Name, string Value);

public sealed class DocumentCapture
{
    public DocumentEvidence? Raw { get; set; }
    public DocumentEvidence? Rendered { get; set; }
    public List<NamedValue> BrowserNavigations { get; set; } = [];
    public List<BrowserTransaction> BrowserResponses { get; set; } = [];
    public List<ResourceRule> ImageRules { get; set; } = [];
    public string? BrowserUrl { get; set; }
    public bool BrowserResponsesCapped { get; set; }
    public string? BrowserRemoteAddress { get; set; }
    public string[]? BrowserCertificateChainSha256 { get; set; }
    public string[]? BrowserSctLogIds { get; set; }
    public string? BrowserTlsProtocol { get; set; }
    public int? NewRenderedTokens { get; set; }
    public bool? TokenComparisonPartial { get; set; }
    public double? NewRenderedTokenFraction { get; set; }
}

public sealed class AnchorSample
{
    public string Href { get; set; } = "";
    public string Literal { get; set; } = "";
    public string Text { get; set; } = "";
    public string Rel { get; set; } = "";
    public string Region { get; set; } = "";
    public string? Left { get; set; }
    public string? Right { get; set; }
    public double? FontPx { get; set; }
    public int? TextByteOffset { get; set; }
    public int? TextByteLength { get; set; }
    public bool? SameHost { get; set; }
    public bool? SameDomain { get; set; }
    public string[] Tokens => Analysis.TextTokens.Tokenize(Text).Take(32).ToArray();
    public string[] ImageUrls { get; set; } = [];
}

public sealed record ImageOccurrence(string Url, string Alt, string? Caption, string? Context, string? Srcset, bool? Visible, string? Link);
public sealed record BrowserTransaction(string Url, string Method, string Kind, int Status, string? Location, string? ContentType, string? Robots, string? FrameOptions, string? FrameAncestors, long? DeclaredBytes = null, bool? FrameCommitted = null)
{
    public string? RequestId { get; init; }
    public string? FrameId { get; init; }
    public string? LoaderId { get; init; }
    public bool? IsMainFrame { get; init; }
    public string? ParentOrigin { get; init; }
}
public sealed record RobotsDecision(string SourceUrl, DateTimeOffset RetrievedAt, string LoadState, string Agent, string? Rule, bool? Allowed);
public sealed record ResourceRule(string Url, string Agent, bool Allowed, string Source, DateTimeOffset? RetrievedAt);
public sealed record RankEdgeShare(string Target, double FoldedWeight, double OutgoingWeight, double Share);
public sealed record IncomingPhrase(string Text, int SameHostOccurrences, int SameDomainOccurrences);
public sealed record Repetition(string Keyword, string Template, int Occurrences, int VisibleTokens, double Fraction);
public sealed record ImageReference(string Url, int SourceCount, string[] SourceSample);
public sealed record DeviceNavigation(string Requested, string? Mobile, string? Desktop);
public sealed record ResourcePolicy(string Source, string Target, string Kind, string? Header, string? Framing, string? ParentOrigin = null, bool? FrameCommitted = null);
public sealed record ResourceSample(string Url, string Kind, double DurationMs, long? TransferBytes, long? EncodedBodyBytes, long? DecodedBodyBytes, int? Status);
public sealed record SectionSample(string Id, int Level, string Heading, string Passage, double HeightPx)
{
    public string NormalizedHeading => string.Join(' ', Analysis.TextTokens.Tokenize(Heading));
}

public sealed record CrawlLimits(int MaxPages, int MaxDepth, int MaxPerPattern, int PerDocumentSample, bool DesktopComparison, bool NetworkIdentity);

public sealed record SearchBreakdown(
    string SearchType, string Dimension, string Key, string? Page, double Clicks, double Impressions)
{
    public string? Source { get; init; }
    public double? Ctr { get; init; }
    public double? Position { get; init; }
}

public sealed record QueryCoverage(string Page, string Query, int DistinctQueryTerms,
    int TitleMatches, int DescriptionMatches, int UrlMatches, int CombinedMatches, double Impressions)
{
    public string[] MatchedTitleTerms { get; init; } = [];
    public string[] MatchedDescriptionTerms { get; init; } = [];
    public string[] MatchedUrlTerms { get; init; } = [];
    public bool? KeywordMatcherTitleMatch { get; init; }
    public double TitleFraction => (double)TitleMatches / DistinctQueryTerms;
    public double DescriptionFraction => (double)DescriptionMatches / DistinctQueryTerms;
    public double CombinedFraction => (double)CombinedMatches / DistinctQueryTerms;
}

public sealed record TitleMatchSummary(string Scope, string Subject, int ObservedQueryPagePairs,
    double IncludedImpressions, double ImpressionWeightedTitleCoverage);

public sealed class PageDiagnostics
{
    public string? Host { get; set; }
    public string? RegistrableDomain { get; set; }
    public string? CountryTldHint { get; set; }
    public string? LocalePathHint { get; set; }
    public string? Representation { get; set; }
    public Dictionary<string, double> Measures { get; set; } = [];
    public List<TermStatistic> Terms { get; set; } = [];
    public List<TextSpan> Sentences { get; set; } = [];
    public List<string> ImageReferrers { get; set; } = [];
    public List<string> Referrers { get; set; } = [];
    public string? Template { get; set; }
    public List<Repetition> Repetitions { get; set; } = [];
    public List<IncomingPhrase> IncomingPhrases { get; set; } = [];
    public List<DirectiveObservation> ImageDirectives { get; set; } = [];
    public List<string> Findings { get; set; } = [];
    public List<string> OutgoingHosts { get; set; } = [];
    public List<RankEdgeShare> IndexableEdges { get; set; } = [];
    public string? TextSample { get; set; }
    public List<DirectiveObservation> Directives { get; set; } = [];
    public List<AlternateCheck> Alternates { get; set; } = [];
    public List<ResourcePolicy> ResourcePolicies { get; set; } = [];
    public List<FragmentCheck> Fragments { get; set; } = [];
    public List<NamedValue> Examples { get; set; } = [];
}

public sealed record TermStatistic(string Term, bool Bigram, int Frequency, int DocumentFrequency, double Idf, double? LocalNpmi);
public sealed record TextSpan(int Start, int End, string Text, int ContextStart, int ContextEnd, string Context);
public sealed record DirectiveObservation(string Source, string Agent, string Name, string? Value, DateTimeOffset? Expiry = null, string? SubjectUrl = null);
public sealed record AlternateCheck(string Language, string? Region, string Target, string State);
public sealed record FragmentCheck(string Target, string Start, string End, string Prefix, string Suffix, int? Matches, int? StartEndMatches, int? PrefixMatches, int? SuffixMatches);
