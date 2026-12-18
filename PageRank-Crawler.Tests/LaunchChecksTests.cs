using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class LaunchChecksTests
{
    const string Old = Site + "/Old?name=A";
    const string New = Site + "/stores/Oxford/";
    const string Live = "https://live.example.test";

    private static SnapshotPage Ok(string url) => new() { Url = url, StatusCode = 200, Indexable = true };
    private static SnapshotPage Redirect(string from, string to, int status = 301) => new()
    {
        Url = from, StatusCode = status, FinalUrl = to,
        Redirects = [new() { From = from, StatusCode = status, To = to }]
    };

    [Fact]
    public void Missing_inputs_do_not_pass_or_infer_a_baseline_from_current_pages()
    {
        var run = Run();
        run.Pages.Add(Ok(New));
        var rows = LaunchChecks.Build(run, null, new Dictionary<string, string>(), []);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Unknown", r.Result));
    }

    [Fact]
    public void Stage_projects_only_the_baseline_origin_and_preserves_case_query_and_slash()
    {
        var baseline = new RunSnapshot { StartUrl = Live + "/", Host = "live.example.test" };
        var old = Live + "/Old?name=A";
        baseline.Pages.AddRange([Ok(old), Ok(Live + "/old?name=A"), Ok(Live + "/unchanged/"),
            new() { Url = Live + "/traffic", GscOnly = true, HasSearchPerformanceRow = true, Impressions = 42 },
            new() { Url = Live + "/404", StatusCode = 404 }, Ok("https://other.test/unchanged/")]);
        var run = Run();
        run.Pages.AddRange([Redirect(Old, New), Ok(New), Ok(Site + "/unchanged/")]);
        var rows = LaunchChecks.Build(run, baseline, new Dictionary<string, string> { [old] = Live + "/stores/Oxford/" }, []);
        var moved = Assert.Single(rows, r => r.SourceUrl == old);
        Assert.Equal("Observed", moved.Result);
        Assert.Equal(Old, moved.TestedUrl);
        Assert.Equal(New, moved.ExpectedUrl);
        Assert.Equal(New, moved.ObservedUrl);
        Assert.Equal(301, moved.Status);
        Assert.Equal(200, moved.DestinationStatus);
        Assert.Contains("production", moved.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(rows, r => r.SourceUrl == Live + "/old?name=A" && r.Result == "Unknown");
        Assert.Contains(rows, r => r.SourceUrl == Live + "/unchanged/" && r.Result == "Observed");
        Assert.Contains(rows, r => r.SourceUrl == Live + "/traffic" && r.Result == "Unknown" && r.Evidence.Contains("42"));
        Assert.DoesNotContain(rows, r => r.SourceUrl == Live + "/404");
        Assert.DoesNotContain(rows, r => r.SourceUrl.StartsWith("https://other.test") && r.Result == "Observed");
    }

    [Fact]
    public void Include_internal_query_page_demand_from_each_baseline_window_without_adding_metrics()
    {
        var baseline = new RunSnapshot
        {
            StartUrl = Live + "/", GscImported = true,
            Gsc = new() { StartDate = "2026-11-01", EndDate = "2026-11-30",
                PreviousStartDate = "2026-10-02", PreviousEndDate = "2026-10-31" }
        };
        var priorOnly = Live + "/Old?name=A";
        var currentOnly = Live + "/current";
        var both = Live + "/both";
        baseline.Pages.Add(new() { Url = both, HasSearchPerformanceRow = true, Impressions = 20 });
        baseline.Queries.AddRange([
            new() { Query = "now", Page = currentOnly, Clicks = 1 },
            new() { Query = "both", Page = both, Impressions = 9 },
            new() { Query = "property", Clicks = 12 },
            new() { Query = "zero", Page = Live + "/zero" }
        ]);
        baseline.PreviousQueries.AddRange([
            new() { Query = "then", Page = priorOnly, Impressions = 100 },
            new() { Query = "also then", Page = priorOnly, Clicks = 1 },
            new() { Query = "both", Page = both, Impressions = 8 },
            new() { Query = "other", Page = "https://other.test/foreign", Impressions = 100 }
        ]);
        var run = Run();
        run.Pages.Add(Ok(Old));
        LaunchRow[] OldUrls() => LaunchChecks.Build(run, baseline, new Dictionary<string, string>(), [])
            .Where(r => r.Check == "Old URL").ToArray();
        var rows = OldUrls();
        Assert.Equal(3, rows.Length);
        var prior = Assert.Single(rows, r => r.SourceUrl == priorOnly);
        Assert.Equal(Old, prior.TestedUrl);
        Assert.Equal("Observed", prior.Result);
        Assert.Contains("previous window", prior.Evidence);
        Assert.Contains("2026-10-02", prior.Evidence);
        Assert.DoesNotContain("current window", prior.Evidence);
        var current = Assert.Single(rows, r => r.SourceUrl == currentOnly);
        Assert.Equal("Unknown", current.Result);
        Assert.Contains("current window", current.Evidence);
        Assert.DoesNotContain("previous window", current.Evidence);
        var overlap = Assert.Single(rows, r => r.SourceUrl == both);
        Assert.Contains("current window", overlap.Evidence);
        Assert.Contains("previous window", overlap.Evidence);
        Assert.Contains("20 impressions", overlap.Evidence);
        Assert.DoesNotContain("17 impressions", overlap.Evidence);
        Assert.DoesNotContain("37 impressions", overlap.Evidence);
        baseline.Gsc.Csv = new();
        Assert.Equal(both, Assert.Single(OldUrls()).SourceUrl);
    }

    [Fact]
    public void Mapping_requires_a_verified_redirect_and_an_observed_indexable_target()
    {
        var run = Run();
        var map = new Dictionary<string, string> { [Old] = New };
        LaunchRow Check() => LaunchChecks.Build(run, null, map, []).Single(r => r.SourceUrl == Old);
        run.Pages.Add(Ok(New));
        Assert.Equal("Unknown", Check().Result);
        run.Pages.Add(Ok(Old));
        Assert.Equal("Review", Check().Result);
        run.Pages[1] = Redirect(Old, New.TrimEnd('/'));
        Assert.Equal("Review", Check().Result);
        run.Pages[1] = Redirect(Old, New, 302);
        Assert.Equal("Review", Check().Result);
        run.Pages[1] = Redirect(Old, New);
        Assert.Equal("Observed", Check().Result);
        run.Pages[0].Indexable = false;
        run.Pages[0].IndexableReason = "noindex";
        Assert.Equal("Review", Check().Result);
        Assert.Contains("noindex", Check().Indexability);
        run.Pages[0] = new() { Url = New, GscOnly = true };
        Assert.Equal("Unknown", Check().Result);
        run.Pages[0] = new() { Url = New, RobotsAllowed = false };
        Assert.Equal("Review", Check().Result);
        run.Pages[0] = new() { Url = New, StatusCode = 404 };
        Assert.Equal("Review", Check().Result);
    }

    [Fact]
    public void Store_needs_a_followed_path_from_start_and_rendered_evidence_at_the_destination()
    {
        var run = Run();
        var page = Ok(New);
        page.Document = new() { Rendered = new() { Anchors = [new() { Text = "Get directions", Href = "https://maps.example.test/route" }] } };
        page.Diagnostics = new() { Representation = "rendered", TextSample = "Hours 8 AM – 6 PM. Free vacuums." };
        run.Pages.AddRange([Ok(run.StartUrl), Ok(Site + "/finder"), page]);
        var link = new SnapshotLink { From = run.StartUrl, To = Site + "/finder" };
        run.Links.AddRange([link, new() { From = link.To, To = New }]);
        LaunchRow Check() => LaunchChecks.Build(run, null, new Dictionary<string, string>(), [New]).Single(r => r.SourceUrl == New);
        var row = Check();
        Assert.Equal("Observed", row.Result);
        Assert.Contains("/finder", row.InternalPath);
        Assert.Contains("8 AM", row.Hours);
        Assert.Contains("vacuums", row.Services);
        Assert.Contains("maps.example.test", row.Directions);
        link.Nofollow = true;
        Assert.NotEqual("Observed", Check().Result);
        link.Nofollow = false;
        link.External = true;
        Assert.NotEqual("Observed", Check().Result);
        link.External = false;
        page.Document.Raw = page.Document.Rendered;
        page.Document.Rendered = null;
        page.Diagnostics.Representation = "raw";
        Assert.Equal("Unknown", Check().Result);
        Assert.All(new[] { Check().Hours, Check().Services, Check().Directions }, s => Assert.Contains("Unknown", s));
        page.Canonical = Site + "/other";
        Assert.Equal("Review", Check().Result);
    }

    [Fact]
    public void Cross_origin_redirects_chains_and_unverified_hops_do_not_pass()
    {
        var baseline = new RunSnapshot { StartUrl = Live + "/" };
        var run = Run();
        var map = new Dictionary<string, string> { [Live + "/Old?name=A"] = New };
        LaunchRow Check() => LaunchChecks.Build(run, baseline, map, []).Single(r => r.Check == "Old URL");
        var redirect = Redirect(Old, Live + "/stores/Oxford/");
        run.Pages.AddRange([redirect, Ok(New)]);
        Assert.Equal("Review", Check().Result);
        Assert.Equal(Live + "/stores/Oxford/", Check().ObservedUrl);
        redirect.FinalUrl = New;
        redirect.Redirects.Add(new() { From = redirect.Redirects[0].To, StatusCode = 308, To = New });
        Assert.Equal("Review", Check().Result);
        Assert.Contains("308", Check().Redirects);
        redirect.Redirects.Clear();
        Assert.Equal("Unknown", Check().Result);
    }

    [Fact]
    public void Headings_and_raw_facts_are_insufficient_and_section_evidence_is_url_specific()
    {
        var run = Run();
        var page = Ok(New);
        page.Diagnostics = new() { Representation = "rendered", TextSample = "Hours Services Directions" };
        page.Document = new() { Rendered = new(), Raw = new() };
        page.Document.Raw.Anchors.Add(new() { Text = "Get directions", Href = "https://maps.example.test" });
        page.VisibilityRenders.Add(new() { RequestUrl = New, FinalUrl = Old, Mode = "mobile", Status = 200,
            VisibleFacts = ["8 AM - 8 PM", "Free vacuums"] });
        run.Pages.AddRange([Ok(run.StartUrl), page]);
        run.Links.Add(new() { From = run.StartUrl, To = New });
        LaunchRow Check() => LaunchChecks.Build(run, null, new Dictionary<string, string>(), [New]).Single(r => r.SourceUrl == New);
        var unknown = Check();
        Assert.All(new[] { unknown.Hours, unknown.Services, unknown.Directions }, s => Assert.Equal("Unknown", s));
        page.VisibilityRenders[0].FinalUrl = New;
        page.VisibilityRenders[0].VisibleFacts.RemoveAt(1);
        page.Document.Rendered.Sections.Add(new("", 2, "Services", "Pilates and yoga", 50));
        page.Document.Rendered.Anchors.Add(new() { Text = "Get directions", Href = "https://maps.example.test/route" });
        var observed = Check();
        Assert.Equal("Observed", observed.Result);
        Assert.Contains("Pilates", observed.Services);
        Assert.Contains("8 PM", observed.Hours);
        page.Document.BrowserUrl = Old;
        Assert.Equal("Review", Check().Result);
        Assert.Equal("Unknown", Check().Directions);
    }
}
