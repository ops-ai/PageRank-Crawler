using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using PageRank_Crawler.Visibility;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class RepairAndPriorityTests
{
    private const string Directory = Site + "/locations/brand/";
    private const string Old = Directory + "oxford-153-south-washington-st/";
    private const string New = Directory + "Oxford-153-south-washington-street/";

    private static Finding Broken(RunSnapshot run, string url, params string[] sources)
    {
        run.Pages.Add(new() { Url = url, StatusCode = 404 });
        run.Issues.Add(new() { Url = url, Code = "error-with-inbound-links" });
        foreach (var source in sources)
            run.Links.Add(new() { From = source, To = url });
        return FindingBuilder.Build(run).Single(f => f.Subject == url);
    }

    private static SnapshotPage Store(RunSnapshot run, string url = New,
        string street = "153 S. Washington Street", string city = "Oxford")
    {
        var page = new SnapshotPage { Url = url, StatusCode = 200, Document = new() { Rendered = new() } };
        page.Document.Rendered.Study.Add(new()
        {
            Kind = "schema.PostalAddress",
            Values = new() { ["streetAddress"] = street, ["addressLocality"] = city }
        });
        run.Pages.Add(page);
        run.Links.Add(new() { From = Directory, To = url, AnchorText = street });
        return page;
    }

    [Fact]
    public void Oxford_is_supported_West_Liberty_requires_verification()
    {
        var run = Run();
        Store(run);
        Store(run, Directory + "pittsburgh-2336-w-liberty-ave/", "2336 W. Liberty Ave", "Pittsburgh")
            .H1 = "Location Coming Soon!";
        var oxford = Assert.Single(RepairAdvisor.Suggest(run, Broken(run, Old, Directory)));
        Assert.Equal("Strong match", oxford.Label);
        Assert.Equal(New, oxford.Url);
        Assert.Contains("directory", oxford.Reason);
        Assert.Contains("structured", oxford.Reason);
        var west = Assert.Single(RepairAdvisor.Suggest(run,
            Broken(run, Directory + "pittsburgh-2310-west-liberty-avenue", Directory)));
        Assert.Equal("Verify address", west.Label);
        Assert.Contains("2310", west.Reason);
        Assert.Contains("2336", west.Reason);
        Assert.Contains("coming soon", west.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("opening", west.Verification);
    }

    [Theory]
    [InlineData("Coming soon")]
    [InlineData("Permanently closed")]
    [InlineData("Closed")]
    [InlineData("Oxford – Temporarily closed")]
    public void Availability_overrides_a_matching_address(string heading)
    {
        var run = Run();
        Store(run).H1 = heading;
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, Broken(run, Old)));
        Assert.Equal("Verify status", candidate.Label);
        Assert.Contains(heading.Split(" – ")[^1], candidate.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static void Profile(RunSnapshot run, string url, string store, string status)
    {
        run.Visibility ??= new();
        run.Visibility.Findings.Add(new(2, "Business Profile and Maps", $"{store} | profile | {url}",
            run.CrawledAt, VisibilityReport.Context, "Dated profile", $"Profile status {status}; expected open True", "", ""));
    }

    [Fact]
    public void Verified_identity_can_bridge_url_changes_but_closures_and_conflicts_override_it()
    {
        var run = Run();
        var finding = Broken(run, Site + "/old-store");
        Store(run);
        Profile(run, finding.Subject, "A", "open");
        Profile(run, New, "A", "open");
        Assert.Equal("Strong match", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        Profile(run, New, "A", "temporarily closed");
        Assert.Equal("Verify status", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);

        var other = Run();
        Store(other);
        Profile(other, Old, "A", "open");
        Profile(other, New, "B", "open");
        var conflict = Assert.Single(RepairAdvisor.Suggest(other, Broken(other, Old)));
        Assert.NotEqual("Strong match", conflict.Label);
        Assert.Contains("identity", conflict.Reason);
    }

    [Fact]
    public void A_slug_alone_is_weak_and_conflicting_structured_data_is_visible()
    {
        var run = Run();
        var finding = Broken(run, Old);
        run.Pages.Add(new() { Url = New, StatusCode = 200 });
        Assert.NotEqual("Strong match", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        run.Pages.RemoveAt(1);
        Store(run, street: "155 South Washington Street");
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, finding));
        Assert.Equal("Verify address", candidate.Label);
        Assert.Contains("155", candidate.Reason);
    }

    [Fact]
    public void Show_policy_alternatives_only_on_direct_internal_successes()
    {
        var run = Run();
        foreach (var url in new[] { Site + "/privacy-notice", Site + "/website-and-mobile-privacy-notice",
            Site + ".invalid/privacy-policy", "https://example.test@outside.test/privacy-notice",
            "ftp://example.test/privacy-notice", Site + "/privacy-settings", Site + "/terms" })
            run.Pages.Add(new() { Url = url, StatusCode = 200 });
        run.Pages.Add(new() { Url = Site + "/old-privacy-notice", StatusCode = 200, FinalUrl = Site + "/privacy-notice" });
        run.Pages.Add(new() { Url = Site + "/redirect-privacy-notice", StatusCode = 302 });
        var policies = RepairAdvisor.Suggest(run, Broken(run, Site + "/privacy-policy"));
        Assert.Equal(new[] { Site + "/privacy-notice", Site + "/website-and-mobile-privacy-notice" },
            policies.Select(p => p.Url));
        Assert.All(policies, p => Assert.Contains("owner", p.Verification));
        Assert.Empty(RepairAdvisor.Suggest(run, Broken(run, Site + "/unrelated")));
    }

    [Fact]
    public void Impact_precedes_reach()
    {
        var run = Run();
        run.Pages.Add(new() { Url = Site, ClickDepth = 0 });
        run.Pages.Add(new() { Url = Site + "/a", ClickDepth = -1 });
        run.Pages.Add(new() { Url = Site + "/b", ClickDepth = -1 });
        var reachable = Broken(run, Site + "/bad", Site);
        var unreachable = Broken(run, Site + "/worse", Site + "/a", Site + "/b");
        var unknown = Broken(run, Site + "/unknown", Site + "/not-saved");
        var review = FindingBuilder.Build(Login()).Single();
        var ordered = FindingPriority.Rank(run, [review, unknown, unreachable, reachable]);
        Assert.Equal(reachable.Id, ordered.First().Finding.Id);
        Assert.Null(ordered.First().Clicks);
        Assert.Equal(new[] { "High", "Medium", "Medium", "Review" }, ordered.Select(f => f.Impact));
        Assert.Contains("no observed path", ordered[1].Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unknown", ordered[2].Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ordered[2].SourcePageRank);
        Assert.Contains("Verify", ordered[0].Verification);
    }

    [Fact]
    public void Search_reach_and_ties_use_distinct_sources_and_only_verified_metrics()
    {
        var run = Run();
        foreach (var (name, clicks, impressions, rank) in new[]
            { ("a", 2, 10, 1), ("b", 1, 15, 1), ("c", 1, 10, 3), ("d", 1, 10, 2), ("e", 0, 0, 1) })
            run.Pages.Add(new() { Url = Site + "/" + name, Clicks = clicks, Impressions = impressions,
                PageRank = rank, HasSearchPerformanceRow = true });
        run.Pages.Add(new() { Url = Site + "/f", Clicks = 100, Impressions = 200, PageRank = 4 });
        var findings = "fedcba".Select(c => Broken(run, Site + "/bad-" + c, Site + "/" + c, Site + "/" + c)
            with { Id = c.ToString() }).ToList();
        findings.Add(findings[0] with { Id = "g" });
        var ordered = FindingPriority.Rank(run, findings);
        Assert.Equal("abcdefg", string.Concat(ordered.Select(f => f.Finding.Id)));
        Assert.Equal("High", ordered[0].Impact);
        Assert.Equal(2, ordered[0].Clicks);
        Assert.Equal(10, ordered[0].Impressions);
        Assert.Equal(0, ordered[4].Clicks);
        Assert.Null(ordered[5].Impressions);
        Assert.Equal("Medium", ordered[5].Impact);
    }

    [Fact]
    public void External_links_cannot_confirm_a_match_and_directory_conflicts_need_review()
    {
        var run = Run();
        var finding = Broken(run, Old);
        var page = Store(run);
        page.Document = null;
        var anchor = run.Links.Single();
        anchor.From = "https://example.test.outside.test/locations/brand/";
        Assert.Equal("Verify address", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        anchor.From = Directory;
        Assert.Equal("Strong match", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        run.Links.Add(new() { From = Directory, To = New, AnchorText = "133 S Washington Street" });
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, finding));
        Assert.Equal("Verify address", candidate.Label);
        Assert.Contains("133", candidate.Reason);
    }

    [Fact]
    public void Adverse_profile_and_page_evidence_take_precedence_even_with_incomplete_data()
    {
        var run = Run();
        var finding = Broken(run, Old);
        var page = Store(run);
        Profile(run, New, "A", "permanently_closed");
        var rows = run.Visibility!.Findings;
        rows[0] = rows[0] with { Outcome = VisibilityReport.Missing };
        Assert.Equal("Verify status", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        rows.Clear();
        page.Document!.Rendered!.Headings.Add(new("h2", "Opening soon"));
        Assert.Equal("Verify status", Assert.Single(RepairAdvisor.Suggest(run, finding)).Label);
        page.Document.BrowserUrl = "https://other.test/";
        Assert.Empty(RepairAdvisor.Suggest(run, finding));
    }

    [Fact]
    public void Unknown_depth_without_a_root_is_distinct_from_unreachable_and_partial_search_is_explained()
    {
        var run = Run();
        run.Pages.Add(new() { Url = Site, ClickDepth = -1, HasSearchPerformanceRow = true,
            Clicks = 1, Impressions = 5, PageRank = 0.2 });
        run.Pages.Add(new() { Url = Site + "/other", ClickDepth = -1, PageRank = 0.5 });
        var finding = Broken(run, Old, Site, Site, Site + "/other");
        var ranked = Assert.Single(FindingPriority.Rank(run, [finding]));
        Assert.Equal("High", ranked.Impact);
        Assert.Contains("unknown", ranked.Explanation);
        Assert.Contains("1 of 2", ranked.Explanation);
        Assert.Equal(0.5, ranked.SourcePageRank);
        Assert.Equal(1, ranked.Clicks);
    }

    [Fact]
    public void An_article_link_does_not_confirm_a_slug_match()
    {
        var run = Run();
        Store(run).Document = null;
        run.Links.Single().From = Site + "/blog/grand-opening";
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, Broken(run, Old)));
        Assert.Equal("Verify address", candidate.Label);
        Assert.DoesNotContain("directory", candidate.Reason);
    }

    [Fact]
    public void Roster_closure_is_a_warning_but_does_not_verify_an_unknown_profile()
    {
        var run = Run();
        Store(run);
        Profile(run, New, "A", "unknown");
        var rows = run.Visibility!.Findings;
        rows[0] = rows[0] with
        {
            Outcome = VisibilityReport.Missing,
            Evidence = "Profile status unknown; expected open False; closure 6/1/2025 to reopening ; local date 1/2/2026."
        };
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, Broken(run, Old)));
        Assert.Equal("Verify status", candidate.Label);
        Assert.Contains("roster", candidate.Reason, StringComparison.OrdinalIgnoreCase);
        Profile(run, Site + "/former-store", "A", "open");
        Assert.Empty(RepairAdvisor.Suggest(run, Broken(run, Site + "/former-store")));
    }

    [Theory]
    [InlineData("Location Coming Soon!", true)]
    [InlineData("Opening soon", true)]
    [InlineData("Closed", true)]
    [InlineData("Closed Sundays", false)]
    [InlineData("Holiday hours: Closed", false)]
    [InlineData("Our Cincinnati store is opening soon", false)]
    public void Secondary_heading_status_agrees_across_repair_and_store_coverage(string heading, bool held)
    {
        var run = Run();
        var store = Store(run);
        store.Canonical = New;
        store.Indexable = true;
        store.Study.Add(new() { Kind = "locationGeo", Values = new() { ["latE7"] = "1", ["lngE7"] = "2" } });
        store.Document!.Rendered!.Headings.Add(new("H4", heading));
        var candidate = Assert.Single(RepairAdvisor.Suggest(run, Broken(run, Old)));
        Assert.Equal(!held, Assert.Single(StoreCoverage.Build(run, new())).Eligible);
        Assert.Equal(held ? "Verify status" : "Strong match", candidate.Label);
    }

    [Fact]
    public void Inactive_inventory_and_owners_override_matching_store_addresses_in_saved_repair_suggestions()
    {
        var run = Run();
        var store = Store(run);
        var issue = Broken(run, Old);
        var inputs = new NeighborhoodInputs { Stores = [new("123", "brand", New, "153 S Washington Street",
            false, run.CrawledAt, "inventory")] };
        var folder = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.WriteCopies(run, [path], inputs);
            using var book = new OfficeOpenXml.ExcelPackage(new FileInfo(path));
            Assert.Contains("Inactive", book.Workbook.Worksheets["Store Coverage"].Cells["D2"].Text);
            Assert.Equal("Verify status", book.Workbook.Worksheets["Fix First"].Cells["I5"].Text);
        }
        finally { folder.Delete(true); }
        store.Study.Add(new() { Kind = "owner", Values = new() { ["active"] = "false" } });
        Assert.Equal("Verify status", Assert.Single(RepairAdvisor.Suggest(run, issue)).Label);
        store.Study[0].Values = new() { ["locationId"] = "123" };
        run.Pages.Last().Study.Add(new() { Kind = "owner", Values = new() { ["locationId"] = "456" } });
        Assert.Equal("Verify address", Assert.Single(RepairAdvisor.Suggest(run, issue)).Label);
    }
}
