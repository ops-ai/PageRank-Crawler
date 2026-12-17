using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public sealed record RankedFinding(Finding Finding, string Impact, string Explanation,
    double? SourcePageRank, double? Clicks, double? Impressions, IReadOnlyList<RepairCandidate> Candidates)
{
    public string Verification => Candidates.Count > 0
        ? string.Join(" ", Candidates.Select(c => c.Verification).Distinct())
        : Finding.Family == "error-with-inbound-links"
            ? "Verify the intended destination with the page owner before editing links."
            : Finding.Action;
}

public static class FindingPriority
{
    public static IReadOnlyList<RankedFinding> Rank(RunSnapshot run, IReadOnlyList<Finding> findings) =>
        Rank(run, findings, StoreCoverage.Build(run, new()));

    internal static IReadOnlyList<RankedFinding> Rank(RunSnapshot run, IReadOnlyList<Finding> findings,
        IReadOnlyList<StoreSite> sites)
    {
        var pages = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var measured = run.Pages.Any(p => !p.GscOnly && p.ClickDepth >= 0);
        var advisor = new RepairAdvisor(run, sites);
        return findings.Select(f => Assess(f, pages, measured, advisor))
            .OrderByDescending(r => r.Impact switch { "High" => 2, "Medium" => 1, _ => 0 })
            .ThenByDescending(r => r.Finding.PageCount)
            .ThenByDescending(r => r.Clicks)
            .ThenByDescending(r => r.Impressions)
            .ThenByDescending(r => r.SourcePageRank)
            .ThenBy(r => r.Finding.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static RankedFinding Assess(Finding finding, Dictionary<string, SnapshotPage> pages,
        bool measured, RepairAdvisor advisor)
    {
        var urls = finding.PageUrls.ToArray();
        var sources = urls.Select(url => pages.GetValueOrDefault(url)).OfType<SnapshotPage>().ToArray();
        var crawled = sources.Where(p => !p.GscOnly).ToArray();
        var search = sources.Where(p => p.HasSearchPerformanceRow == true).ToArray();
        double? clicks = search.Length > 0 ? search.Sum(p => p.Clicks) : null;
        double? impressions = search.Length > 0 ? search.Sum(p => p.Impressions) : null;
        var rank = crawled.Max(PageRankSheet.Raw);
        var depth = crawled.Where(p => p.ClickDepth >= 0).Min(p => (int?)p.ClickDepth);
        var impact = finding.List == WorkList.Review ? "Review"
            : depth.HasValue || clicks > 0 ? "High" : "Medium";
        var path = depth.HasValue ? $"Minimum click depth from home is {depth}."
            : measured && crawled.Length > 0 ? "No observed path from home."
            : "Path from home unknown.";
        if (measured && crawled.Length > 0 && crawled.Length < urls.Length)
            path += $" Pages with unknown paths {urls.Length - crawled.Length}.";
        var traffic = clicks.HasValue
            ? $"Search Console covers {search.Length} of {urls.Length} affected URLs ({clicks} clicks, {impressions} impressions)."
            : "Search traffic unknown.";
        var weight = rank.HasValue ? $"Highest source PageRank {rank:G4}." : "Source PageRank unknown.";
        var explanation = $"{finding.Reason} {path} {traffic} {weight}";
        return new(finding, impact, explanation, rank, clicks, impressions, advisor.Suggest(finding));
    }
}
