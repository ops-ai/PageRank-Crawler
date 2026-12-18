using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Reporting;

public static class FindingBuilder
{
    private const string Broken = "error-with-inbound-links";
    private const int Prefix = 12;

    public static string Id(string host, string family, string subject) =>
        "SEO-" + Digest(host, family, subject)[..Prefix];

    private static string Digest(string host, string family, string subject)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8);
        // BinaryWriter prefixes each UTF-8 string with its byte length.
        writer.Write(host.ToLowerInvariant());
        writer.Write(family);
        writer.Write(subject);
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }

    internal static bool CoverageOnly(string family, SnapshotPage? page) => family switch
    {
        "high-pagerank-low-impressions" => page is not { HasSearchPerformanceRow: true, HasIndexablePageRank: true },
        "keyword-on-low-pagerank-page" => page?.HasIndexablePageRank != true,
        _ => false
    };

    public static IReadOnlyList<Finding> Build(RunSnapshot run)
    {
        var pages = run.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var links = run.Links.Where(l => !l.External && !l.Nofollow).ToLookup(l => l.To, StringComparer.Ordinal);
        var keywords = run.KeywordHits.ToLookup(hit => hit.Keyword, StringComparer.Ordinal);
        var pairs = run.Duplicates.ToLookup(p => p.Url, StringComparer.Ordinal);
        var groups = run.Issues.Where(i => !CoverageOnly(i.Code, pages.GetValueOrDefault(i.Url)))
            .GroupBy(i => (i.Code, Subject: Subject(i, pages.GetValueOrDefault(i.Url))))
            .ToDictionary(g => g.Key, g => g.ToList());
        MergeSharedFields(groups);

        var findings = new List<Finding>();
        foreach (var ((family, subject), issues) in groups)
        {
            var page = pages.GetValueOrDefault(issues[0].Url);
            var (action, reason) = IssueGuide.Decision(family, subject, issues, page);
            var list = WorkList.Review;
            IReadOnlyList<FindingEvidence> evidence;
            switch (family)
            {
                case Broken:
                    if (page?.StatusCode >= 400 && subject.Length > 0) list = WorkList.Fix;
                    else
                    {
                        action = "Recheck the destination before changing the links.";
                        reason = "The snapshot lacks a matching HTTP error.";
                    }
                    evidence = BrokenLinks(issues, page, links[subject], run.CrawledAt);
                    break;
                case "keyword-cannibalization":
                    var hits = keywords[subject];
                    var placements = hits.ToLookup(hit => hit.Url, StringComparer.Ordinal);
                    evidence = Analysis.IssueDetector.CompetingPages(hits, pages).Order(StringComparer.Ordinal)
                        .Select(url =>
                        {
                            var pageHits = placements[url];
                            var title = pageHits.Any(h => h.TitleHits > 0);
                            var h1 = pageHits.Any(h => h.H1Hits > 0);
                            var placement = title && h1 ? "Title and H1" : title ? "Title" : "H1";
                            return new FindingEvidence(family, subject, url, null, null, placement,
                                "Keyword matches", "Shared words alone do not establish competing search intent.",
                                Known(pages[url].Http?.StartedAt ?? run.CrawledAt));
                        }).ToArray();
                    if (evidence.Count < 2)
                    {
                        reason = "The saved issue reports overlap but the competing pages cannot be confirmed.";
                        if (evidence.Count == 0)
                            evidence = [new(family, subject, null, null, null, issues[0].Detail, "Crawl issue",
                                "Page matches unavailable. The recorded best URL may not compete.", Known(run.CrawledAt), 0)];
                    }
                    break;
                case "near-duplicate":
                    evidence = Similarity(issues, pairs[subject], run.CrawledAt);
                    break;
                default:
                    if (family == "redirect-loop" && HasLoop(page?.Redirects)) list = WorkList.Fix;
                    else if (family == "redirect-loop")
                    {
                        action = "Verify the redirect path before changing any rules.";
                        reason = "The saved hops do not demonstrate a loop.";
                    }
                    evidence = issues.Select(i => Observation(i, pages.GetValueOrDefault(i.Url), run)).ToArray();
                    break;
            }
            findings.Add(new("", family, subject, list, action, reason, evidence) { Issues = issues });
        }

        findings.AddRange(SignalChecks.Build(run));
        if (run.Visibility != null) findings.AddRange(VisibilityDecisions(run.Visibility));
        var host = run.Host;
        if (host.Length == 0 && Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var start)) host = start.Host;
        return AssignIds(findings, host);
    }

    private static Finding[] AssignIds(List<Finding> findings, string host)
    {
        var keyed = findings.Select(f => f with { FullKey = Digest(host, f.Family, f.Subject) }).ToArray();
        var prefixes = keyed.ToLookup(f => f.FullKey[..Prefix], StringComparer.Ordinal);
        return keyed.Select(f =>
        {
            var prefix = f.FullKey[..Prefix];
            return f with { Id = "SEO-" + (prefixes[prefix].Count() > 1 ? f.FullKey : prefix) };
        }).ToArray();
    }

    private static string Subject(Issue issue, SnapshotPage? page) => issue.Code switch
    {
        "duplicate-title" when page?.Title.Length > 0 => page.Title,
        "duplicate-h1" when page?.H1.Length > 0 => page.H1,
        "orphan-page" when page?.IndexableReason is "indexable" or "noindex" or "redirect" => page.IndexableReason,
        "missing-h1" or "missing-meta-description" => Template(issue.Url),
        "keyword-without-page" or "query-missing-from-keywords" => "keywords.txt",
        "striking-distance" or "keyword-cannibalization" or "keyword-on-low-pagerank-page" => Term(issue),
        _ => issue.Url
    };

    private static string Template(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        return parts switch
        {
            ["locations", var directory] when directory.StartsWith("locations-", StringComparison.Ordinal)
                => "/locations/locations-*",
            ["locations", var brand, _] when brand.Length > 0 => $"/locations/{brand}/{{store}}",
            _ => url
        };
    }

    private static string Term(Issue issue)
    {
        // The detector prefixes the unquoted keyword, which may itself contain quotation marks.
        if (issue.Code == "keyword-cannibalization")
        {
            int separator = issue.Detail.LastIndexOf(" is targeted by ", StringComparison.Ordinal);
            if (separator > 0) return issue.Detail[..separator];
        }
        var first = issue.Detail.IndexOf('"');
        var last = issue.Detail.LastIndexOf('"');
        if (first >= 0 && last > first) return issue.Detail[(first + 1)..last];
        return issue.Detail;
    }

    private static void MergeSharedFields(Dictionary<(string Code, string Subject), List<Issue>> groups)
    {
        foreach (var ((code, value), titles) in groups.ToArray())
        {
            if (code != "duplicate-title" || !groups.TryGetValue(("duplicate-h1", value), out var headings)) continue;
            var urls = titles.Select(i => i.Url).ToHashSet(StringComparer.Ordinal);
            if (urls.Count < 2 || !urls.SetEquals(headings.Select(i => i.Url))) continue;
            titles.AddRange(headings);
            groups.Remove(("duplicate-h1", value));
        }
    }

    private static bool HasLoop(List<RedirectHop>? hops)
    {
        if (hops == null || hops.Count == 0) return false;
        var current = hops[0].From;
        var visited = new HashSet<string>(StringComparer.Ordinal) { current };
        foreach (var hop in hops)
        {
            if (current.Length == 0 || hop.From != current || hop.To.Length == 0) return false;
            if (!visited.Add(hop.To)) return true;
            current = hop.To;
        }
        return false;
    }

    private static FindingEvidence[] BrokenLinks(List<Issue> issues, SnapshotPage? page,
        IEnumerable<SnapshotLink> links, DateTimeOffset crawl)
    {
        var target = issues[0].Url;
        var at = Known(page?.Http?.StartedAt ?? crawl);
        var rows = links.Select(link => new FindingEvidence(Broken, target, link.From, link.From, target,
            page?.StatusCode > 0 ? $"HTTP {page.StatusCode}" : issues[0].Detail,
            "Internal link and HTTP response", "", at, link.Count, link.AnchorText, link.Region)).ToArray();
        if (rows.Length > 0) return rows;
        return issues.Select(i => new FindingEvidence(Broken, target, null, null, target, i.Detail,
            "Crawl issue", "No followed internal link was saved for this destination.", at, 0)).ToArray();
    }

    private static List<FindingEvidence> Similarity(List<Issue> issues, IEnumerable<NearDuplicate> pairs, DateTimeOffset at)
    {
        var rows = pairs.Select(pair => new FindingEvidence("near-duplicate", pair.Url, pair.Url, null,
            pair.OtherUrl, $"Distance {pair.Distance}", "Near duplicates", "", Known(at))).ToList();
        if (rows.Count < issues.Count)
        {
            // For a partial capture, match the detector's detail to each recorded pair.
            // Never assume that the two input lists have the same order.
            var recorded = rows.GroupBy(row => $"{row.Value} from {row.TargetUrl}")
                .ToDictionary(g => g.Key, g => g.Count());
            foreach (var issue in issues)
            {
                if (recorded.GetValueOrDefault(issue.Detail) > 0)
                {
                    recorded[issue.Detail]--;
                    continue;
                }
                rows.Add(new(issue.Code, issue.Url, issue.Url.Length > 0 ? issue.Url : null, null, null,
                    issue.Detail, "Crawl issue", "Comparison pair unavailable.", Known(at)));
            }
        }
        return rows;
    }

    private static DateTimeOffset? Known(DateTimeOffset time) => time == default ? null : time;

    private static FindingEvidence Observation(Issue issue, SnapshotPage? page, RunSnapshot run)
    {
        var url = string.IsNullOrWhiteSpace(issue.Url) || issue.Code == "crawl-trap" ? null : issue.Url;
        var row = new FindingEvidence(issue.Code, issue.Url, url, null, null, issue.Detail, "Crawl issue", "",
            Known(page?.Http?.StartedAt ?? run.CrawledAt));
        switch (issue.Code)
        {
            case "duplicate-title" when page?.Title.Length > 0:
                return row with { Value = page.Title, Source = "Page title" };
            case "duplicate-h1" when page?.H1.Length > 0:
                return row with { Value = page.H1, Source = "H1" };
            case "redirect-loop" when page?.Redirects.Count > 0:
                return row with
                {
                    Value = string.Join(" → ", page.Redirects.Select(hop => hop.From).Append(page.Redirects[^1].To)),
                    Source = "Redirect hops"
                };
            case "orphan-page":
                return row with
                {
                    Source = "Sitemap and link graph",
                    Value = $"{page?.IndexableReason} {issue.Detail}".Trim(),
                    TargetUrl = page?.IndexableReason == "redirect" ? page.FinalUrl : null
                };
            case "keyword-without-page" or "keyword-on-low-pagerank-page":
                return row with { Subject = Term(issue), Source = "Crawl configuration" };
            case "indexable-not-indexed" or "google-canonical-mismatch":
                return row with { Source = "URL Inspection", ObservedAt = page?.InspectedAt };
            case "query-missing-from-keywords" or "striking-distance" or "high-pagerank-low-impressions" or "gsc-page-not-crawled":
                return row with
                {
                    Subject = issue.Code is "query-missing-from-keywords" or "striking-distance" ? Term(issue) : issue.Url,
                    Source = run.Gsc is { } gsc ? $"Search Console {gsc.Source} {gsc.StartDate}–{gsc.EndDate}" : "Search Console",
                    ObservedAt = null,
                    Limit = url == null ? "Property query without a paired page."
                        : page?.HasSearchPerformanceRow != true ? "No verified page performance row." : ""
                };
            default:
                return row;
        }
    }

    private static IEnumerable<Finding> VisibilityDecisions(VisibilityReport report)
    {
        var groups = report.Findings.Where(Actionable)
            .Select(f => (Row: f, Identity: VisibilityIdentity(f)))
            .GroupBy(f => (f.Row.Check, f.Row.Surface, f.Identity.Subject));
        foreach (var observations in groups)
        {
            var (check, surface, subject) = observations.Key;
            var family = $"visibility-{check}-{surface}";
            var name = VisibilityReport.Catalog.FirstOrDefault(c => c.Id == check)?.Name ?? $"Visibility check {check}";
            var evidence = observations.Select(item =>
            {
                var f = item.Row;
                return new FindingEvidence(family, f.Subject, item.Identity.Url, null, null,
                    f.Evidence, f.Source, f.Limit, Known(f.ObservedAt), Citation: f.Citation, Surface: surface,
                    Outcome: f.Outcome);
            }).ToArray();
            yield return new("", family, subject, WorkList.Review,
                $"Verify the evidence with the owner before changing {surface}.", name, evidence);
        }
    }

    private static (string Subject, string? Url) VisibilityIdentity(VisibilityFinding finding)
    {
        // StoreChecks emits "store | profile | landing URL". The first two fields identify
        // the decision even if the landing page changes. Keep the full subject on the evidence.
        var subject = finding.Subject;
        if (finding.Check is 1 or 2 or 3 or 4 or 6 &&
            subject.Split(" | ") is [var store, var profile, var url] && IsPage(url))
            return ($"{store} | {profile}", url);

        return (subject, IsPage(subject) ? subject : null);

        static bool IsPage(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
    }

    private static bool Actionable(VisibilityFinding finding)
    {
        if (finding.Outcome == VisibilityReport.Discrepancy) return true;
        if (finding.Outcome != VisibilityReport.Confirmed) return false;
        // StoreChecks emits confirmations only for duplicates, restrictions and suspensions.
        // A free-text history may mention an earlier failure. Only accept a complete status.
        return finding.Check is 3 or 6 or 7 || finding.Check == 14 && Regex.IsMatch(
            finding.Evidence.Trim(),
            @"\A(?:video\s+(?:is\s+)?)?(?:not\s+indexed|not\s+eligible|ineligible)\.?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
