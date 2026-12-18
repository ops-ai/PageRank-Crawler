using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public sealed class SearchPlanTests
{
    private const string Term = "wash near me";
    private const string First = Site + "/Store";
    private const string Second = Site + "/store";

    private static GscQueryRow Row(string query = Term, string page = "", double impressions = 100,
        double clicks = 0, double position = 5) =>
        new() { Query = query, Page = page, Impressions = impressions, Clicks = clicks,
            Ctr = clicks / impressions, Position = position };

    private static RunSnapshot Imported()
    {
        var run = Run();
        run.GscImported = true;
        run.Gsc = new() { StartDate = "2026-03-08", EndDate = "2026-03-14",
            PreviousStartDate = "2026-03-01", PreviousEndDate = "2026-03-07" };
        return run;
    }

    private static IReadOnlyList<SearchOpportunity> Plan(RunSnapshot run) =>
        SearchPlan.Build(run, ["Test brand"], new Dictionary<string, string>());

    [Fact]
    public void Prioritize_by_impressions_within_brand_segments_and_explain_ambiguous_or_missing_aliases()
    {
        var run = Imported();
        run.PropertyQueries = [Row("test-brand wash", impressions: 9000), Row("wash", clicks: 50),
            Row("contest brand", impressions: 150), Row("quick wash", impressions: 300)];
        var rows = SearchPlan.Build(run, ["Test Brand"], new Dictionary<string, string>(), ["Quick"]);
        Assert.Equal(["contest brand", "wash", "quick wash", "test-brand wash"], rows.Select(r => r.Query));
        Assert.Equal(["Unbranded", "Unbranded", "Unknown", "Branded"], rows.Select(r => r.Brand));
        Assert.Contains("quick", rows[2].BrandReason);
        Assert.Contains("test brand", rows[3].BrandReason);
        Assert.All(SearchPlan.Build(run, ["", " -- "], new Dictionary<string, string>()), row =>
        {
            Assert.Equal("Unknown", row.Brand);
            Assert.NotNull(row.Current);
        });
    }

    [Fact]
    public void Property_metrics_and_deltas_stay_independent_of_page_appearances_and_url_case()
    {
        var run = Imported();
        run.PropertyQueries = [Row(position: 2.5)];
        run.PreviousPropertyQueries = [Row(clicks: 9, position: 6)];
        run.Queries = [Row(page: First, impressions: 60), Row(page: Second, impressions: 80, position: 1)];
        run.PreviousQueries = [Row(page: First)];
        var row = Assert.Single(SearchPlan.Build(run, ["Test Brand"], new Dictionary<string, string> { ["Wash near ME"] = First }));
        Assert.Same(run.PropertyQueries[0], row.Current);
        Assert.Equal(-9d, row.ClickChange);
        Assert.Equal(-3.5, row.PositionChange);
        Assert.True(row.Competition);
        Assert.Equal(Second, row.Pages[0].Page);
        Assert.Equal(First, Assert.Single(row.PreviousPages).Page);
        Assert.Equal("Push for #1", row.Priority);
        Assert.Equal(First, row.TargetUrl);
        Assert.Contains("another", row.Alignment);
        Assert.Contains("intent", row.NextStep);
    }

    [Fact]
    public void A_tied_target_is_not_a_mismatch_based_on_url_order()
    {
        var run = Imported();
        run.Queries = [Row(page: First), Row(page: Second)];
        var row = Assert.Single(SearchPlan.Build(run, [], new Dictionary<string, string> { [Term] = Second }));
        Assert.True(row.Competition);
        Assert.Contains("tied", row.Alignment);
        Assert.DoesNotContain("redirects", row.NextStep);
    }

    [Fact]
    public void Csv_preserves_query_only_evidence_even_with_page_metrics_and_keyword_target()
    {
        var run = Imported();
        run.Gsc!.Csv = new();
        run.Queries = [Row()];
        run.Pages = [new() { Url = First, StatusCode = 200, Indexable = true, Impressions = 100 }];
        run.KeywordHits = [new() { Keyword = "WASH NEAR ME", Url = First, H1Hits = 1 }];
        var row = Assert.Single(Plan(run));
        Assert.Same(run.Queries[0], row.Current);
        Assert.Empty(row.Pages);
        Assert.Equal(First, row.TargetUrl);
        Assert.Contains("Unknown", row.Alignment);
        Assert.Null(row.ClickChange);
        Assert.Null(row.PositionChange);
        Assert.Contains("query", row.NextStep);
    }

    [Fact]
    public void Prior_only_and_page_only_queries_do_not_become_zeroes_or_property_totals()
    {
        var run = Imported();
        run.Queries = [Row("a b", First, position: 1)];
        run.PreviousPropertyQueries = [Row("a-b", clicks: 8)];
        run.PreviousQueries = [Row("c", First)];
        var plan = Plan(run);
        Assert.Equal(3, plan.Count);
        Assert.All(plan, row =>
        {
            Assert.Null(row.Current);
            Assert.Null(row.PositionChange);
            Assert.Null(row.ClickChange);
        });
        Assert.Equal("Defend #1 (page only)", plan[0].Priority);
        Assert.Equal("a b", plan[0].Query);
        Assert.Equal("Verify coverage", plan.Single(r => r.Query == "a-b").Priority);
        Assert.Empty(plan.Single(r => r.Query == "c").Pages);
    }

    [Fact]
    public void Ambiguous_or_weak_keyword_evidence_cannot_choose_a_location()
    {
        var run = Imported();
        run.Queries = [Row(page: First)];
        run.Pages = [new() { Url = First, StatusCode = 200, Indexable = true },
            new() { Url = Second, StatusCode = 200, Indexable = true }];
        run.KeywordHits = [new() { Url = First, Keyword = Term, BodyCount = 10 },
            new() { Url = Second, Keyword = "wash", TitleHits = 1 }];
        Assert.Empty(Assert.Single(Plan(run)).TargetUrl);
        run.KeywordHits.Add(new() { Url = First, Keyword = Term, TitleHits = 1 });
        run.KeywordHits.Add(new() { Url = Second, Keyword = Term, UrlHits = 1 });
        Assert.Empty(Assert.Single(Plan(run)).TargetUrl);
        run.Pages[0].Indexable = false;
        var mapped = Assert.Single(Plan(run));
        Assert.Equal(Second, mapped.TargetUrl);
        Assert.Contains("Mismatch", mapped.Alignment);
        var manual = Assert.Single(SearchPlan.Build(run, [], new Dictionary<string, string> { [Term] = First }));
        Assert.Equal(First, manual.TargetUrl);
        Assert.Contains("Manual", manual.TargetReason);
    }

    [Fact]
    public void Project_only_for_alignment_and_infer_the_target_from_the_candidate()
    {
        var baseline = Imported();
        baseline.Queries = [Row(page: First + "?plan=A")];
        baseline.Pages = [new() { Url = Second, StatusCode = 200, Indexable = true }];
        baseline.KeywordHits = [new() { Keyword = Term, Url = Second, TitleHits = 1 }];
        var candidate = Run();
        candidate.StartUrl = "https://stage.test:8443/preview";
        const string target = "https://stage.test:8443/Store?plan=A";
        candidate.Pages = [new() { Url = target, StatusCode = 200, Indexable = true }];
        candidate.KeywordHits = [new() { Keyword = Term, Url = target, H1Hits = 1 }];

        var row = Assert.Single(SearchPlan.Build(baseline, [], new Dictionary<string, string>(), candidate: candidate));
        Assert.Equal("Leading path matches", row.Alignment);
        Assert.Equal(target, row.TargetUrl);
        Assert.Equal(First + "?plan=A", Assert.Single(row.Pages).Page);
        Assert.DoesNotContain("redirects", row.NextStep);
        candidate.KeywordHits.Clear();
        Assert.Empty(Assert.Single(SearchPlan.Build(baseline, [], new Dictionary<string, string>(), candidate: candidate)).TargetUrl);
    }

    [Theory]
    [InlineData("https://stage.test/Store", First, "Leading path matches")]
    [InlineData(First, First, "Leading page matches")]
    [InlineData("https://stage.test/Store", Second, "Mismatch")]
    [InlineData("https://stage.test/Store/", First, "Mismatch")]
    [InlineData("https://stage.test/Store?plan=A", First, "Mismatch")]
    [InlineData("https://stage.test:8443/Store", First, "Mismatch")]
    [InlineData("http://stage.test/Store", First, "Mismatch")]
    [InlineData("https://stage.test.other.test/Store", First, "Mismatch")]
    [InlineData("https://stage.test/Store", "https://other.test/Store", "Mismatch")]
    public void Only_the_crawl_origins_can_share_an_exact_path_and_query(string target, string observed, string expected)
    {
        var baseline = Imported();
        baseline.Queries = [Row(page: observed)];
        var candidate = Run();
        candidate.StartUrl = "https://stage.test/";
        var row = Assert.Single(SearchPlan.Build(baseline, [], new Dictionary<string, string> { [Term] = target },
            candidate: candidate));
        Assert.StartsWith(expected, row.Alignment);
        Assert.Equal(target, row.TargetUrl);
        Assert.Equal(observed, Assert.Single(row.Pages).Page);
    }

    [Fact]
    public void Proposed_new_urls_need_no_crawl_or_query_history()
    {
        var row = Assert.Single(SearchPlan.Build(Run(), [], new Dictionary<string, string> { [Term] = Second }));
        Assert.Equal(Term, row.Query);
        Assert.Equal(Second, row.TargetUrl);
        Assert.Equal("Establish baseline", row.Priority);
        Assert.Null(row.Current);
        Assert.Empty(row.Pages);
    }

    [Theory]
    [InlineData("Image")]
    [InlineData("")]
    public void Unverified_web_scope_keeps_csv_metrics_without_a_web_position_priority(string searchType)
    {
        var run = Imported();
        run.Gsc!.Csv = new();
        if (searchType != "") run.Gsc.Csv.Filters.Add(new("Search type", searchType));
        run.Queries = [Row(position: 1)];
        var row = Assert.Single(Plan(run));
        Assert.Equal("Verify coverage", row.Priority);
        Assert.Same(run.Queries[0], row.Current);
        Assert.Empty(row.Pages);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-03-06")]
    [InlineData("2026-03-09")]
    public void Absent_unequal_or_overlapping_windows_have_no_delta(string previousEnd)
    {
        var run = Imported();
        run.Gsc!.PreviousEndDate = previousEnd;
        run.PropertyQueries = [Row()];
        run.PreviousPropertyQueries = [Row(clicks: 8)];
        var row = Assert.Single(Plan(run));
        Assert.Null(row.ClickChange);
        Assert.Null(row.PositionChange);
        Assert.Equal(8, row.Previous!.Clicks);
    }

    [Fact]
    public void Duplicate_property_rows_do_not_create_an_inferred_total_or_change()
    {
        var run = Imported();
        run.PropertyQueries = [Row()];
        run.PreviousPropertyQueries = [Row(clicks: 8), Row(clicks: 4)];
        var row = Assert.Single(Plan(run));
        Assert.Null(row.Previous);
        Assert.Null(row.ClickChange);
        Assert.Null(row.PositionChange);
        Assert.Contains("duplicate", row.NextStep);
    }

    [Fact]
    public void An_explicit_brand_can_disambiguate_a_shorter_phrase()
    {
        var run = Imported();
        run.PropertyQueries = [Row("Quick wash plaza"), Row("quick stop")];
        var rows = SearchPlan.Build(run, ["quick wash"], new Dictionary<string, string>(), ["quick"]);
        Assert.Equal("Branded", rows.Single(r => r.Query == "Quick wash plaza").Brand);
        Assert.Equal("Unknown", rows.Single(r => r.Query == "quick stop").Brand);
    }

    [Theory]
    [InlineData(0, "Verify position")]
    [InlineData(1, "Defend #1")]
    [InlineData(1.1, "Push for #1")]
    [InlineData(2, "Push for #1")]
    [InlineData(7.9, "Push for #1")]
    [InlineData(8, "Reach top results")]
    [InlineData(20, "Reach top results")]
    [InlineData(20.1, "Build relevance")]
    public void Do_not_round_an_average_to_number_one(double position, string priority)
    {
        var run = Imported();
        run.PropertyQueries = [Row(position: position)];
        run.PreviousPropertyQueries = [Row()];
        var row = Assert.Single(Plan(run));
        Assert.Equal(priority, row.Priority);
        if (position == 0) Assert.Null(row.PositionChange);
        Assert.NotEmpty(row.NextStep);
    }
}
