using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Tests;

public class FindingHistoryTests
{
    private const string A = "https://example.org/A", B = "https://example.org/B", C = "https://example.org/C";
    private const string Target = "https://example.org/dead", Broken = "error-with-inbound-links";

    private static SnapshotPage Page(string url) => new()
    {
        Url = url, Indexable = true, StatusCode = 200, Title = url, Document = new() { Rendered = new() }
    };

    private static RunSnapshot Run(int day, bool missing = false)
    {
        var run = new RunSnapshot
        {
            Host = "example.org", StartUrl = "https://example.org/", Pages = [Page(A)],
            CrawledAt = new(2026, 12, day, 1, 0, 0, TimeSpan.Zero), Limits = new(100, 10, 10, 100, false, false)
        };
        if (missing)
        {
            run.Pages[0].Title = "";
            run.Issues.Add(new() { Url = A, Code = "missing-title", Detail = $"No title on day {day}" });
        }
        return run;
    }

    private static HistoryRow One(RunSnapshot run, params RunSnapshot[] prior) =>
        Assert.Single(FindingHistory.Compare(run, prior));

    [Fact]
    public void Repeat_import_is_one_baseline()
    {
        var copy = Run(2, true);
        copy.Host = "EXAMPLE.ORG";
        copy.StartUrl = "https://EXAMPLE.ORG:443";
        copy.CrawledAt = copy.CrawledAt.ToOffset(TimeSpan.FromHours(-5));
        var other = Run(1, true);
        other.Host = "other.org";
        var first = One(Run(2, true), copy, other, Run(3, true));
        Assert.Equal("Baseline", first.Status);
        Assert.Null(first.NetChange);
        Assert.Null(first.PreviousPages);
        Assert.Empty(first.Added);
    }

    [Fact]
    public void Recheck_requires_evidence()
    {
        var older = Run(1);
        older.Pages.AddRange([Page(B), Page(C), new() { Url = Target, StatusCode = 404 }]);
        older.Issues.Add(new() { Code = Broken, Url = Target });
        foreach (var url in new[] { A, B, C })
            older.Links.Add(new() { From = url, To = Target });

        var current = Run(2);
        current.Pages.AddRange([Page(B), new() { Url = Target, StatusCode = 404 }]);
        current.Links.Add(new() { From = A, To = Target, Count = 99, AnchorText = "Changed" });
        current.Issues.Add(new() { Code = Broken, Url = Target });
        var partial = One(current, older);
        Assert.Equal("Persistent", partial.Status);
        Assert.Null(partial.NetChange);
        Assert.Equal(3, partial.PreviousPages);
        Assert.Equal(1, partial.ObservedPages);
        Assert.Equal(B, Assert.Single(partial.Removed));
        Assert.Equal(C, Assert.Single(partial.Unverified));

        current.Issues.Clear();
        current.Pages[^1].StatusCode = 200;
        Assert.Equal("Unverified", One(current, older).Status);
        current.Pages.Add(Page(C));
        var resolved = One(current, older);
        Assert.Equal("Resolved", resolved.Status);
        Assert.Equal(-3, resolved.NetChange);
        Assert.Contains(resolved.PriorEvidence, e => e.SourceUrl == C && e.Value == "HTTP 404");
    }

    [Fact]
    public void A_verified_clear_separates_persistence_from_regression()
    {
        var clear = Run(1);
        var issue = Run(2, true);
        var present = Run(3, true);
        var fixedRun = Run(4);
        Assert.Equal("New", One(issue, clear).Status);
        Assert.Equal("Persistent", One(present, clear, issue).Status);
        Assert.Equal("Resolved", One(fixedRun, clear, issue, present).Status);
        var recurring = One(Run(5, true), fixedRun, issue, clear, present, present);
        Assert.Equal("Regression", recurring.Status);
        Assert.Equal(1, recurring.NetChange);
        var failed = Run(4);
        failed.Pages[0].Error = "timeout";
        var gap = One(failed, present);
        Assert.Equal("Unverified", gap.Status);
        Assert.Equal(present.CrawledAt, gap.LastVerifiedAt);
        Assert.Equal("Persistent", One(Run(5, true), present, failed).Status);
        var missing = Run(1, true);
        missing.Issues.Clear();
        Assert.Equal("Baseline", One(issue, missing).Status);
    }

    [Fact]
    public void Unknown_after_verified_clear_preserves_the_last_verified_state()
    {
        var issue = Run(1, true);
        var fixedRun = Run(2);
        var skipped = Run(3);
        skipped.Pages.Clear();
        var row = One(skipped, issue, fixedRun);
        Assert.Equal("Unverified", row.Status);
        Assert.Equal("Clear", row.LastVerifiedState);
        Assert.Equal(fixedRun.CrawledAt, row.LastVerifiedAt);
        Assert.Equal(0, row.PreviousPages);
        Assert.Equal(A, Assert.Single(row.Unverified));
        Assert.Null(row.NetChange);
        Assert.Equal("Regression", One(Run(4, true), issue, fixedRun, skipped).Status);
    }

    [Fact]
    public void Only_comparable_checks_clear()
    {
        var old = Run(1, true);
        old.GscImported = true;
        old.Pages[0].IndexablePageRank = 1;
        old.Pages[0].HasSearchPerformanceRow = true;
        old.Issues.Add(new() { Code = "high-pagerank-low-impressions", Url = A });
        old.Issues.Add(new() { Code = "rendered-only-content", Url = A });
        old.Issues.Add(new() { Code = "indexable-not-indexed", Url = A });
        old.Issues.Add(new() { Code = "unknown-detector", Url = A });
        var current = Run(2);
        current.Limits = current.Limits! with { MaxPages = 1 };
        var rows = FindingHistory.Compare(current, [old]);
        Assert.Equal(4, rows.Count(r => r.Status == "Unverified"));
        Assert.Equal("missing-title", Assert.Single(rows, r => r.Status == "Resolved").PriorEvidence.Single().Check);
        current.GscImported = true;
        Assert.Equal(4, FindingHistory.Compare(current, [old]).Count(r => r.Status == "Unverified"));
        current.Pages[0].Http = new() { BodyTruncated = true };
        Assert.All(FindingHistory.Compare(current, [old]), r => Assert.Equal("Unverified", r.Status));
    }

    [Fact]
    public void Query_keyword_and_store_subjects_survive_missing_inputs()
    {
        var old = Run(1);
        old.GscImported = true;
        old.Issues.AddRange([new() { Code = "query-missing-from-keywords", Detail = "\"red\" missing" },
            new() { Code = "query-missing-from-keywords", Detail = "\"blue\" missing" },
            new() { Code = "keyword-without-page", Detail = "Missing \"red\"" }]);
        old.Visibility = new();
        old.Visibility.Findings.Add(new(2, "Maps", "s1 | profile | " + A, old.CrawledAt,
            VisibilityReport.Discrepancy, "owner", "closed", "", ""));
        var current = Run(2);
        current.GscImported = true;
        current.Issues.Add(new() { Code = "query-missing-from-keywords", Detail = "\"red\" changed" });
        current.Visibility = new();
        current.Visibility.Findings.Add(old.Visibility.Findings[0] with { Subject = "s1 | profile | " + B });
        var rows = FindingHistory.Compare(current, [old]);
        Assert.Equal(3, rows.Count);
        Assert.Equal(2, rows.Count(r => r.Status == "Persistent"));
        Assert.Contains(rows, r => r.Status == "Persistent" && r.Unverified.SequenceEqual(["blue"]));
        Assert.Equal("red", Assert.Single(Assert.Single(rows, r => r.Status == "Unverified").Unverified));
    }

    [Fact]
    public void Split_and_merge_follow_atomic_membership_even_when_labels_change()
    {
        static RunSnapshot Duplicates(int day, bool joined)
        {
            var run = Run(day);
            run.Pages.Add(Page(B));
            foreach (var page in run.Pages)
            {
                page.Title = "Shared";
                page.H1 = joined ? page.Title : "New";
                run.Issues.Add(new() { Code = "duplicate-title", Url = page.Url });
                run.Issues.Add(new() { Code = "duplicate-h1", Url = page.Url });
            }
            return run;
        }
        var joined = Duplicates(1, true);
        var split = Duplicates(2, false);
        var rows = FindingHistory.Compare(split, [joined]);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal("Persistent", row.Status);
            Assert.Contains(FindingBuilder.Build(joined).Single().Id, row.Predecessors);
        });
        var merged = One(Duplicates(3, true), split);
        Assert.Equal("Persistent", merged.Status);
        Assert.Equal(2, merged.Predecessors.Count);
        Assert.Equal(2, merged.PreviousPages);
        Assert.Equal(0, merged.NetChange);
        var incomplete = Run(3);
        incomplete.Pages[0].Title = "Shared";
        Assert.Equal("Unverified", One(incomplete, joined).Status);
    }

    [Fact]
    public void Failed_or_partial_rechecks_cannot_remove_a_link_or_clear_other_checks()
    {
        var old = Run(1);
        old.Links.Add(new() { From = A, To = Target });
        old.Pages.Add(new() { Url = Target, StatusCode = 404 });
        old.Issues.Add(new() { Code = Broken, Url = Target });
        var next = Run(2);
        next.Pages[0].Document!.Rendered!.SampleLimitReached = true;
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].Document!.Rendered!.SampleLimitReached = false;
        next.Pages[0].OutboundLinks = 1;
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].OutboundLinks = 0;
        next.Pages[0].Document!.Rendered!.Anchors.Add(new() { Href = Target });
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].Document!.Rendered!.Anchors.Clear();
        Assert.Equal("Resolved", One(next, old).Status);
    }

    [Fact]
    public void Inspections_must_be_fresh_and_successful()
    {
        var old = Run(1);
        old.GscImported = true;
        old.Issues.Add(new() { Code = "indexable-not-indexed", Url = A });
        old.Pages[0].InspectedAt = old.CrawledAt;
        var next = Run(2);
        next.GscImported = true;
        next.Pages[0].IndexVerdict = "PASS";
        next.Pages[0].InspectedAt = old.CrawledAt;
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].InspectedAt = next.CrawledAt;
        next.Pages[0].GooglePageFetchState = "BLOCKED_ROBOTS_TXT";
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].GooglePageFetchState = "SUCCESSFUL";
        Assert.Equal("Resolved", One(next, old).Status);
    }

    [Fact]
    public void Lowering_the_impression_threshold_is_not_a_repair()
    {
        static RunSnapshot Import(int day, int threshold)
        {
            var run = Run(day);
            run.Pages[0].IndexablePageRank = 1;
            Gsc.GscInsights.Apply(run, new() { Pages = [new() { Url = A, Impressions = 5 }] },
                new() { LowImpressionThreshold = threshold }, new(new Uri(run.StartUrl)), []);
            return run;
        }
        var old = Import(1, 10);
        var next = Import(2, 1);
        Assert.Single(old.Issues);
        Assert.Empty(next.Issues);
        Assert.Equal("Unverified", One(next, old).Status);
    }

    [Theory]
    [InlineData("indexable-not-indexed")]
    [InlineData("google-canonical-mismatch")]
    public void A_cached_inspection_cannot_clear_an_undated_observation(string code)
    {
        var old = Run(1);
        old.GscImported = true;
        old.Issues.Add(new() { Code = code, Url = A });
        var next = Run(2);
        next.GscImported = true;
        next.Pages[0].IndexVerdict = "PASS";
        next.Pages[0].GooglePageFetchState = "SUCCESSFUL";
        next.Pages[0].GoogleCanonical = A;
        next.Pages[0].InspectedAt = old.CrawledAt.AddHours(-1);
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages[0].InspectedAt = next.CrawledAt;
        Assert.Equal("Resolved", One(next, old).Status);
    }

    [Theory]
    [InlineData(200, 260, false)]
    [InlineData(50, 95, false)]
    [InlineData(100, 151, true)]
    [InlineData(5, 90, true)]
    public void Rendered_content_recheck_uses_the_detector_rule(int raw, int rendered, bool positive)
    {
        var old = Run(1);
        old.Issues.Add(new() { Code = "rendered-only-content", Url = A });
        var next = Run(2);
        var page = next.Pages[0];
        page.RawWordCount = raw;
        page.WordCount = rendered;
        page.Document!.Raw = new();
        var detected = Analysis.IssueDetector.Detect(next, [], new()).Any(i => i.Code == "rendered-only-content");
        Assert.Equal(positive, detected);
        Assert.Equal(positive ? "Unverified" : "Resolved", One(next, old).Status);
        page.Document.TokenComparisonPartial = true;
        Assert.Equal("Unverified", One(next, old).Status);
    }

    [Fact]
    public void An_incomplete_rank_graph_cannot_clear_low_impressions()
    {
        var old = Run(1);
        old.Pages.Add(Page(B));
        old.GscImported = true;
        old.Pages[0].IndexablePageRank = 1;
        old.Pages[0].HasSearchPerformanceRow = true;
        old.Issues.Add(new() { Code = "high-pagerank-low-impressions", Url = A });
        var next = Run(2);
        next.GscImported = true;
        next.Pages[0].HasSearchPerformanceRow = true;
        next.Pages[0].Impressions = 50;
        Assert.Equal("Unverified", One(next, old).Status);
        next.Pages.Add(Page(B));
        Assert.Equal("Unverified", One(next, old).Status);
        next.Limits = next.Limits! with { MaxDepth = 1 };
        Assert.Equal("Unverified", One(next, old).Status);
    }

    [Fact]
    public void A_pair_reversed_by_crawl_order_preserves_membership()
    {
        static RunSnapshot Pair(int day, string left, string right)
        {
            var run = Run(day);
            run.Pages.Add(Page(B));
            run.Issues.Add(new() { Code = "near-duplicate", Url = left });
            run.Duplicates.Add(new() { Url = left, OtherUrl = right });
            return run;
        }
        var row = One(Pair(2, B, A), Pair(1, A, B));
        Assert.Equal("Persistent", row.Status);
        Assert.Empty(row.Added);
        Assert.Empty(row.Removed);
    }

    [Fact]
    public async Task Saved_history_orders_by_capture_skips_aliases_and_records_gaps()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var host = Path.Combine(folder.FullName, "example.org");
            await RunSnapshotStore.SaveAsync(Run(2), Path.Combine(host, "a"), default);
            await RunSnapshotStore.SaveAsync(Run(1, true), Path.Combine(host, "z"), default);
            await RunSnapshotStore.SaveAsync(Run(3, true), Path.Combine(host, "current"), default);
            var malformed = Run(1);
            malformed.CrawledAt = malformed.CrawledAt.AddHours(3);
            malformed.Links.Add(null!);
            await RunSnapshotStore.SaveAsync(malformed, Path.Combine(host, "null-link"), default);
            Directory.CreateDirectory(Path.Combine(host, "bad"));
            File.WriteAllText(Path.Combine(host, "bad", "snapshot.json"), "{");
            Directory.CreateDirectory(Path.Combine(host, "20261201-120000"));
            var current = Run(3, true);
            var row = Assert.Single(FindingHistory.CompareSaved(current, folder.FullName));
            Assert.Equal("Regression", row.Status);
            Assert.Contains("gap", row.ScopeNote);
            Assert.Equal(3, current.Study.Count(r => r.Kind == "historyGap"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Workbook_keeps_baselines_navigable_and_prior_evidence_for_resolutions()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "history.xlsx");
            var old = Run(1, true);
            old.Pages[0].Study.Add(new() { Kind = "locationGeo", Source = "raw",
                Values = new() { ["latE7"] = "400000000", ["lngE7"] = "-830000000" } });
            ExcelReport.Write(old, path);
            using (var package = new ExcelPackage(new FileInfo(path)))
            {
                var sheets = package.Workbook.Worksheets;
                var history = sheets["Finding History"];
                Assert.Equal(sheets["Store Coverage"].Index + 1, history.Index);
                Assert.Contains(history.Cells, c => c.Text == "Baseline");
                Assert.Contains(history.Cells, c => c.Formula.Contains("Affected Pages") && c.Formula.Contains("MATCH"));
            }
            var current = Run(2);
            ExcelReport.WriteCopies(current, [path], history: FindingHistory.Compare(current, [old]));
            using var resolved = new ExcelPackage(new FileInfo(path));
            var cells = resolved.Workbook.Worksheets["Finding History"].Cells;
            Assert.Contains(cells, c => c.Text.Contains("No title on day 1"));
            Assert.Contains(cells, c => c.Text == "Resolved");
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("Image", "US", "2026-10-02", "2026-10-04", false)]
    [InlineData("Web", "UK", "2026-10-02", "2026-10-04", false)]
    [InlineData("Web", "US", "2026-09-01", "2026-09-03", false)]
    [InlineData("Web", "US", "2026-10-01", "2026-10-03", false)]
    [InlineData("Web", "US", "2026-10-02", "2026-10-09", false)]
    [InlineData("Web", "US", "", "", false)]
    [InlineData("", "US", "2026-10-02", "2026-10-04", false)]
    [InlineData("Web", "US", "2026-10-02", "2026-10-04", true)]
    public void Query_changes_require_matching_scope_and_fresh_comparable_periods(
        string type, string country, string start, string end, bool comparable)
    {
        var old = Run(1);
        var next = Run(2);
        old.GscImported = next.GscImported = true;
        old.Gsc = new() { StartDate = "2026-10-01", EndDate = "2026-10-03",
            Csv = new() { Filters = [new("Search type", "Web"), new("Country", "US")] } };
        next.Gsc = new() { StartDate = start, EndDate = end,
            Csv = new() { Filters = [new("Country", country), new("Search type", type)] } };
        var issue = new Issue { Code = "striking-distance", Detail = "\"wash\" averages position 10" };
        old.Issues.Add(issue);
        old.Queries.Add(new() { Query = "wash", Position = 10, Impressions = 50 });
        next.Queries.Add(new() { Query = "wash", Position = 1, Impressions = 50 });
        Assert.Equal(comparable ? "Resolved" : "Unverified", One(next, old).Status);
        next.Queries[0].Position = 4;
        Assert.Equal("Unverified", One(next, old).Status);
        old.Issues.Clear();
        next.Issues.Add(issue);
        old.Queries[0].Position = 1;
        next.Queries[0].Position = 10;
        Assert.Equal(comparable ? "New" : "Baseline", One(next, old).Status);
        next.Gsc = null;
        Assert.Equal("Baseline", One(next, old).Status);
    }

    [Fact]
    public void Keyword_competition_tracks_pages_and_defers_missing_rechecks()
    {
        var old = Run(1);
        var next = Run(2);
        foreach (var run in new[] { old, next })
        {
            run.Pages.Add(Page(B));
            run.KeywordHits.Add(new() { Keyword = "wash", Url = A, TitleHits = 1 });
            run.KeywordHits.Add(new() { Keyword = "wash", Url = B, H1Hits = 1 });
            run.Issues.Add(new() { Code = "keyword-cannibalization", Url = B, Detail = "wash is targeted by A, B" });
        }
        next.Pages.Add(Page(C));
        next.KeywordHits[1].Url = C;
        var change = One(next, old);
        Assert.Equal(C, Assert.Single(change.Added));
        Assert.Equal(B, Assert.Single(change.Unverified));
        Assert.Null(change.NetChange);
        next.KeywordHits.Add(new() { Keyword = "wash", Url = B, BodyCount = 1 });
        Assert.Equal(B, Assert.Single(One(next, old).Removed));
    }
}
