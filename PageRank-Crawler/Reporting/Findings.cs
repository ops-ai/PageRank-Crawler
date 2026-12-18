using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public enum WorkList { Fix, Review }

public sealed record FindingEvidence(
    string Check,
    string Subject,
    string? PageUrl,
    string? SourceUrl,
    string? TargetUrl,
    string Value,
    string Source,
    string Limit,
    DateTimeOffset? ObservedAt,
    int Occurrences = 1,
    string AnchorText = "",
    string Region = "",
    string Citation = "",
    string Surface = "",
    string Outcome = "");

public sealed record Finding(
    string Id,
    string Family,
    string Subject,
    WorkList List,
    string Action,
    string Reason,
    IReadOnlyList<FindingEvidence> Evidence)
{
    public string FullKey { get; init; } = "";

    // The original rows are independent of link fan-out and display consolidation.
    public IReadOnlyList<Issue> Issues { get; init; } = [];

    public IEnumerable<string> PageUrls => Evidence.SelectMany(AffectedPages).Distinct(StringComparer.Ordinal);
    public int PageCount => PageUrls.Count();

    private static IEnumerable<string> AffectedPages(FindingEvidence row)
    {
        var page = row.Check == "error-with-inbound-links" ? row.SourceUrl : row.PageUrl;
        if (!string.IsNullOrEmpty(page)) yield return page;
        if (row.Check == "near-duplicate" && !string.IsNullOrEmpty(row.TargetUrl)) yield return row.TargetUrl;
    }
}
