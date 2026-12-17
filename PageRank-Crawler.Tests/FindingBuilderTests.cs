using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using PageRank_Crawler.Visibility;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class FindingBuilderTests
{
    [Fact]
    public void One_login_decision_preserves_both_checks()
    {
        var run = Login();
        var groups = FindingBuilder.Build(run);
        var group = Assert.Single(groups);
        Assert.Equal(6, group.PageCount);
        Assert.Equal(12, group.Evidence.Count);
        Assert.Equal("Login", group.Subject);
        Assert.Equal(WorkList.Review, group.List);
        Assert.All(group.Evidence, row => Assert.Equal("Login", row.Value));
        foreach (var page in run.Pages)
            Assert.Equal(new[] { "duplicate-h1", "duplicate-title" },
                group.Evidence.Where(e => e.PageUrl == page.Url).Select(e => e.Check).Order().ToArray());

        run.Pages[0].H1 = "login";
        var split = FindingBuilder.Build(run);
        Assert.Equal(new[] { 1, 5, 6 }, split.Select(g => g.PageCount).Order().ToArray());
        Assert.Equal(group.Id, split.Single(g => g.Family == "duplicate-title").Id);
    }

    [Fact]
    public void Orphans_require_distinct_navigation_indexing_and_redirect_decisions()
    {
        var run = Run();
        foreach (var (reason, size) in new[] { ("indexable", 23), ("noindex", 19), ("redirect", 1) })
            for (int i = 0; i < size; i++)
            {
                var url = $"{Site}/{reason}/{i}";
                run.Pages.Add(new() { Url = url, IndexableReason = reason, Indexable = reason == "indexable", FinalUrl = Site });
                run.Issues.Add(new() { Code = "orphan-page", Url = url });
            }
        var groups = FindingBuilder.Build(run);
        var counts = groups.Select(g => g.PageCount);
        Assert.Equal(new[] { 1, 19, 23 }, counts.Order().ToArray());
        Assert.Equal(3, groups.Select(g => g.Action).Distinct().Count());
        Assert.All(groups, g => Assert.Equal(WorkList.Review, g.List));
        Assert.Equal(Site, groups.Single(g => g.PageCount == 1).Evidence.Single().TargetUrl);
        run.Pages[0].IndexableReason = "unknown status";
        var ambiguous = FindingBuilder.Build(run).Single(g => g.Subject == run.Pages[0].Url);
        Assert.Contains("unknown status", ambiguous.Reason);
    }

    [Fact]
    public void Missing_urls_and_unknown_checks_still_have_evidence()
    {
        var run = Run();
        run.Issues = [new() { Code = "future-check", Detail = "new evidence" },
            new() { Code = "missing-title", Url = Site + "/unavailable", Detail = "recorded" }];
        var groups = FindingBuilder.Build(run);
        Assert.Equal(2, groups.Count);
        Assert.All(groups, group =>
        {
            Assert.Equal(WorkList.Review, group.List);
            Assert.NotEmpty(group.Action);
            Assert.Equal(group.Issues.Single().Detail, group.Evidence.Single().Value);
        });
        var unknown = groups.Single(g => g.Family == "future-check");
        Assert.Null(unknown.Evidence.Single().PageUrl);
        Assert.Equal(0, unknown.PageCount);
    }

    [Fact]
    public void Visibility_keeps_actionable_status_provenance_and_identity()
    {
        var run = Run();
        var report = run.Visibility = new VisibilityReport();
        report.Add(4, "one | profile | " + Site, run.CrawledAt, VisibilityReport.Discrepancy, "owner", "phone differs");
        report.Add(4, "two | profile | " + Site, run.CrawledAt, VisibilityReport.Discrepancy, "owner", "hours differ");
        report.Add(7, "account", run.CrawledAt, VisibilityReport.Confirmed, "owner", "account suspended");
        report.Add(14, Site, run.CrawledAt, VisibilityReport.Confirmed, "owner", "Video indexed");
        report.Add(14, Site, run.CrawledAt, VisibilityReport.Confirmed, "owner", "Video not indexed");
        foreach (var outcome in new[] { VisibilityReport.Context, VisibilityReport.Missing, VisibilityReport.Inapplicable })
            report.Add(2, Site, run.CrawledAt, outcome, "owner", "coverage only");

        var groups = FindingBuilder.Build(run);
        Assert.Equal(4, groups.Count);
        Assert.All(groups, group =>
        {
            Assert.Equal(WorkList.Review, group.List);
            var row = Assert.Single(group.Evidence);
            Assert.Equal("owner", row.Source);
            Assert.Equal(run.CrawledAt, row.ObservedAt);
            Assert.NotEmpty(row.Limit);
            Assert.NotEmpty(row.Citation);
            Assert.NotEmpty(row.Surface);
        });
        Assert.Contains(groups, g => g.Evidence[0].Value == "Video not indexed");
    }

    [Fact]
    public void Broken_links_reconcile_each_issue_once_across_edit_locations()
    {
        var run = Run();
        var target = Site + "/broken";
        run.Pages.Add(new() { Url = target, StatusCode = 404 });
        run.Issues.Add(new() { Code = "error-with-inbound-links", Url = target, Detail = "original" });
        run.Links = [
            new() { From = Site, To = target, Region = "nav", AnchorText = "Link", Count = 3 },
            new() { From = Site, To = target, Region = "footer" },
            new() { From = Site + "/", To = target },
            new() { From = Site + "/other", To = target, Nofollow = true },
            new() { From = Site + "/other", To = target, External = true }
        ];
        var group = Assert.Single(FindingBuilder.Build(run));
        Assert.Same(run.Issues[0], Assert.Single(group.Issues));
        Assert.Equal(WorkList.Fix, group.List);
        Assert.Equal(2, group.PageCount);
        Assert.Equal(5, group.Evidence.Sum(e => e.Occurrences));
        Assert.All(group.Evidence, row => Assert.Equal(target, row.TargetUrl));
        var nav = group.Evidence.Single(e => e.Region == "nav");
        Assert.Equal("Link", nav.AnchorText);
        Assert.Equal(Site, nav.SourceUrl);

        run.Links.Clear();
        var gap = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal(0, gap.PageCount);
        Assert.Equal("original", gap.Evidence.Single().Value);
        Assert.NotEmpty(gap.Evidence.Single().Limit);
        run.Pages.Clear();
        Assert.Equal(WorkList.Review, Assert.Single(FindingBuilder.Build(run)).List);
    }

    [Fact]
    public void Only_a_demonstrated_loop_is_a_fix()
    {
        var run = Run();
        run.Issues.Add(new() { Code = "redirect-loop", Url = Site });
        run.Pages.Add(new() { Url = Site, Redirects = [new() { From = Site, To = Site + "/b" }] });
        Assert.Equal(WorkList.Review, Assert.Single(FindingBuilder.Build(run)).List);
        run.Pages[0].Redirects.Add(new() { From = Site + "/b", To = Site });
        Assert.Equal(WorkList.Fix, Assert.Single(FindingBuilder.Build(run)).List);
    }

    [Fact]
    public void Missing_fields_share_only_matching_templates()
    {
        var run = Run();
        foreach (var path in new[] { "/locations/locations-a", "/locations/locations-b/", "/locations/brand/a",
            "/locations/brand/b/", "/locations/other/a", "/locations/brand/a/events", "/faq", "/FAQ" })
            foreach (var code in new[] { "missing-h1", "missing-meta-description" })
                run.Issues.Add(new() { Code = code, Url = Site + path });
        var groups = FindingBuilder.Build(run);
        Assert.Equal(12, groups.Count);
        Assert.Equal(4, groups.Count(g => g.PageCount == 2));
    }

    [Fact]
    public void Similarity_keeps_comparison_and_partners_while_keywords_keep_individual_terms()
    {
        var run = Run();
        foreach (var term in new[] { "one", "two" })
        {
            run.Duplicates.Add(new() { Url = Site, OtherUrl = Site + "/" + term, Distance = term.Length });
            run.Issues.Add(new() { Code = "near-duplicate", Url = Site, Detail = "legacy text" });
            run.Issues.Add(new() { Code = "keyword-without-page", Detail = $"No target for \"{term}\"" });
            run.Issues.Add(new() { Code = "query-missing-from-keywords", Url = Site, Detail = $"\"{term}\" has impressions" });
        }
        var groups = FindingBuilder.Build(run);
        Assert.Equal(3, groups.Count);
        var similar = groups.Single(g => g.Family == "near-duplicate");
        Assert.Equal(3, similar.PageCount);
        Assert.Equal(2, similar.Evidence.Count);
        Assert.Equal(new[] { Site + "/one", Site + "/two" }, similar.Evidence.Select(e => e.TargetUrl).Order().ToArray());
        Assert.All(similar.Evidence, row => Assert.Equal(Site, row.PageUrl));
        foreach (var settings in groups.Except([similar]))
            Assert.Equal(new[] { "one", "two" }, settings.Evidence.Select(e => e.Subject).Order().ToArray());
        Assert.Equal(0, groups.Single(g => g.Family == "keyword-without-page").PageCount);
    }

    [Fact]
    public void Id_ignores_order_copy_size_and_scores_but_preserves_ordinal_subject()
    {
        var run = Login();
        var before = Assert.Single(FindingBuilder.Build(run));
        Assert.StartsWith("SEO-", before.Id);
        Assert.Equal(64, before.FullKey.Length);
        Assert.Equal(FindingBuilder.Id(run.Host, before.Family, before.Subject), before.Id);
        run.Host = run.Host.ToUpperInvariant();
        run.Pages.Reverse();
        run.Issues.Reverse();
        run.Issues.RemoveRange(0, 2);
        run.Issues[0].Detail = "edited";
        run.Issues[0].Priority++;
        run.Pages[1].PageRank++;
        Assert.Equal(before.Id, Assert.Single(FindingBuilder.Build(run)).Id);

        Assert.Equal(6, run.Pages.Select(p => FindingBuilder.Id("host", "broken", p.Url)).Distinct().Count());
        Assert.NotEqual(FindingBuilder.Id("host", "a", "b"), FindingBuilder.Id("other", "a", "b"));
        Assert.NotEqual(FindingBuilder.Id("host", "a|b", "c"), FindingBuilder.Id("host", "a", "b|c"));
    }

    [Fact]
    public void Store_identity_survives_a_landing_page_change_and_surfaces_stay_separate()
    {
        var run = Run();
        var report = run.Visibility = new VisibilityReport();
        foreach (var path in new[] { "/old", "/new" })
            report.Add(4, "store | profile | " + Site + path, run.CrawledAt, VisibilityReport.Discrepancy, "owner", "changed");
        report.Findings.Add(report.Findings[0] with { Surface = "Other surface" });
        var groups = FindingBuilder.Build(run);
        Assert.Equal(2, groups.Count);
        var profile = groups.Single(g => g.Evidence.Count == 2);
        Assert.Equal("store | profile", profile.Subject);
        Assert.Equal(2, profile.PageCount);
        Assert.Equal(report.Findings[0].Subject, profile.Evidence[0].Subject);
        Assert.Equal(Site + "/old", profile.Evidence[0].PageUrl);
    }

    [Fact]
    public void Partial_similarity_capture_does_not_depend_on_input_order()
    {
        var run = Run();
        run.Duplicates.Add(new() { Url = Site, OtherUrl = Site + "/two", Distance = 1 });
        foreach (var term in new[] { "one", "two" })
            run.Issues.Add(new() { Code = "near-duplicate", Url = Site, Detail = $"Distance 1 from {Site}/{term}" });
        var group = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal(2, group.Issues.Count);
        Assert.Contains(group.Evidence, e => e.TargetUrl == Site + "/two");
        Assert.Contains(group.Evidence, e => e.Value == run.Issues[0].Detail && e.Limit.Length > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Unknown_page_performance_cannot_claim_measured_zero(bool? hasRow)
    {
        var run = Run();
        var issue = new Issue { Code = "high-pagerank-low-impressions", Url = Site, Detail = "0 impressions" };
        run.Issues.Add(issue);
        run.Pages.Add(new() { Url = Site, HasSearchPerformanceRow = hasRow, Indexable = true, IndexablePageRank = .5 });

        Assert.Empty(FindingBuilder.Build(run));
        Assert.Same(issue, Assert.Single(run.Issues));
        Assert.Equal("0 impressions", issue.Detail);

        run.Pages[0].HasSearchPerformanceRow = true;
        var group = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal(WorkList.Review, group.List);
        Assert.Same(issue, Assert.Single(group.Issues));
        var row = Assert.Single(group.Evidence);
        Assert.Equal("0 impressions", row.Value);
        Assert.Null(row.ObservedAt);
        Assert.Empty(row.Limit);
    }

    [Theory]
    [InlineData("Video indexed, previously not indexed", false)]
    [InlineData("Previously ineligible", false)]
    [InlineData("Video not eligible", true)]
    [InlineData("Video is not indexed.", true)]
    [InlineData("Ineligible", true)]
    public void Only_unambiguous_current_video_failures_are_actionable(string decision, bool actionable)
    {
        var run = Run();
        var report = run.Visibility = new VisibilityReport();
        report.Add(14, Site, run.CrawledAt, VisibilityReport.Confirmed, "owner", decision);
        var groups = FindingBuilder.Build(run);
        if (actionable)
        {
            var group = Assert.Single(groups);
            Assert.Equal(WorkList.Review, group.List);
            Assert.Equal(decision, Assert.Single(group.Evidence).Value);
        }
        else
            Assert.Empty(groups);
        Assert.Equal(decision, Assert.Single(report.Findings).Evidence);
    }
}
