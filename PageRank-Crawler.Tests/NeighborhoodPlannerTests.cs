using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class NeighborhoodPlannerTests
{
    private const string Root = "https://stores.example/";
    private const string Parent = Root + "locations/columbus";
    private static readonly DateOnly Date = new(2026, 12, 10);
    private static readonly NeighborhoodArea North = new("north", "Columbus", "OH", "US",
        "Short North", 40, -83, "City map", Date) { Imported = true };
    private static readonly LocalEvidence Local = new("north", "Field survey", Date,
        "Use the signed east entrance during market closures", Parent);

    private static StoreSite Site(string id, double latitude = 40, string reason = "") =>
        new(id, "Blue", Root + id, id + " Main St, Columbus, OH", latitude, -83, reason == "", reason, "Roster", null);
    private static readonly StoreSite[] Stores = [Site("1"), Site("2", 40.01), Site("3", 40.04)];

    private static SnapshotPage Page(string url, string title) =>
        new() { Url = url, Canonical = url, Title = title, StatusCode = 200, Indexable = true };
    private static RunSnapshot Crawl() => new()
    {
        Host = "stores.example", StartUrl = Root, GscImported = true,
        Gsc = new() { StartDate = "2026-11-01", EndDate = "2026-11-30", Source = "API" },
        Queries = [new() { Query = "car wash Short North, Columbus OH", Impressions = 6 }],
        Pages = [Page(Parent, "Columbus locations"), .. Stores.Select(s => Page(s.Url, "Car wash"))],
        Links = [new() { From = Parent, To = Stores[0].Url }]
    };

    [Fact]
    public void Expands_to_third_eligible_site_only()
    {
        var plan = NeighborhoodPlanner.Select([(Site("1"), 1.2), (Site("2"), 1.61),
            (Site("4", reason: "Coming soon"), 1.83), (Site("3"), 2.58), (Site("5"), 3)]);
        Assert.Equal(2.58, plan.RadiusMiles, 2);
        Assert.Equal(3, plan.CandidateIds.Count);
        Assert.Equal(2, plan.WithinTwo);
        Assert.Single(plan.Held);
    }

    [Fact]
    public void Applies_exact_boundaries_stable_ties_and_distinct_sites()
    {
        var near = NeighborhoodPlanner.Select([(Site("4"), 2), (Site("3"), 2), (Site("1"), .1),
            (Site("2"), 2), (Site("1") with { Url = Root + "alias" }, .2), (Site("2"), 2)]);
        Assert.Equal(2, near.RadiusMiles);
        Assert.Equal(["1", "2", "3"], near.CandidateIds);
        Assert.Equal(4, near.WithinTwo);
        var few = NeighborhoodPlanner.Select([(Site("4"), 5.001), (Site("3"), 5), (Site("2"), 2.001)]);
        Assert.Equal(["2", "3"], few.CandidateIds);
        Assert.Equal(0, few.WithinTwo);
        Assert.Equal(5, few.RadiusMiles);
        Assert.Empty(NeighborhoodPlanner.Select([]).CandidateIds);
    }

    [Fact]
    public void Discovers_across_brands_and_city_boundaries_and_keeps_explicit_empty_places()
    {
        var far = North with { Id = "south", City = "Houston", Latitude = 30 };
        var sites = new[] { Site("1"), Site("2", 40.01) with { Brand = "Red", Address = "2 Road, Dublin, OH" },
            Site("3", 40.02, "Ambiguous physical identity") };
        var plans = NeighborhoodPlanner.Build(Crawl(), new() { Areas = [North with { Selected = true },
            far with { Imported = false, Manual = true }, far with { Id = "skip", City = "Austin" }] }, sites);
        Assert.Equal(2, plans.Count);
        var first = plans.Single(p => p.Area.Id == "north");
        Assert.True(first.Automatic && first.Manual);
        Assert.Equal(["1", "2"], first.CandidateIds);
        Assert.Single(first.Selection.Held);
        var distant = plans.Single(p => p.Area.Id == "south");
        Assert.True(distant.Manual && !distant.Automatic);
        Assert.Empty(distant.CandidateIds);
        var retained = Assert.Single(NeighborhoodPlanner.Build(Crawl(), new() { Areas = [North] }, sites));
        Assert.True(retained.Automatic && !retained.Manual);
        Assert.Equal(0.691, retained.Selection.Candidates[1].Miles, 3);
    }

    private static NeighborhoodPlan Plan(RunSnapshot run, LocalEvidence? local, NeighborhoodArea? area = null) =>
        Assert.Single(NeighborhoodPlanner.Build(run, new() { Areas = [area ?? North],
            LocalEvidence = local == null ? [] : [local] }, Stores));

    [Fact]
    public void Decision_uses_demand_and_local_value()
    {
        var run = Crawl();
        var verified = Plan(run, Local);
        Assert.Equal("Create", verified.Decision);
        Assert.Contains("2026-11-30", verified.Demand);
        Assert.Contains("Property", verified.Demand);
        Assert.Equal("Defer", Plan(run, null).Decision);
        Assert.Equal("Defer", Plan(run, Local, North with { CoordinateConflict = true }).Decision);
        run.Pages[0].Indexable = false;
        Assert.Equal("Defer", Plan(run, Local).Decision);
        run.Pages[0].Indexable = true;
        run.Queries.Clear();
        var unknown = Plan(run, Local);
        Assert.Equal("Defer", unknown.Decision);
        Assert.Contains("Unknown", unknown.Demand);
        run.Pages[1].Title = "Short North car wash";
        var covered = Plan(run, Local);
        Assert.Equal("Improve", covered.Decision);
        Assert.Equal(Stores[0].Url, covered.CoverageUrl);
    }

    [Theory]
    [InlineData("Short North Columbus restaurants")]
    [InlineData("car wash jobs Short North Columbus")]
    [InlineData("car wash Short North")]
    [InlineData("car wash Short North Houston")]
    [InlineData("car wash Short Northern Columbus")]
    public void Rejects_unrelated_or_ambiguous_query_evidence(string query)
    {
        var run = Crawl();
        run.Queries[0].Query = query;
        Assert.Equal("Defer", Plan(run, Local).Decision);
    }

    [Fact]
    public void Keeps_markets_and_query_scopes_separate_and_distinguishes_zero_from_unknown()
    {
        var run = Crawl();
        run.Queries.Add(new() { Query = run.Queries[0].Query, Page = Parent, Clicks = 2, Impressions = 3 });
        var other = North with { Id = "other", City = "Houston", Latitude = 30, Selected = true };
        var plans = NeighborhoodPlanner.Build(run, new() { Areas = [North, other] }, Stores);
        var demand = plans.Single(p => p.Area.Id == North.Id).Demand;
        Assert.Contains("Property", demand);
        Assert.Contains(Parent, demand);
        Assert.Contains("Unknown", plans.Single(p => p.Area.Id == other.Id).Demand);
        run.Queries.RemoveAt(1);
        run.Queries[0].Impressions = 0;
        var zero = Plan(run, Local);
        Assert.DoesNotContain("Unknown", zero.Demand);
        Assert.Equal("Defer", zero.Decision);
    }

    [Fact]
    public void Detects_existing_guide_and_redirects_and_blocks_repeating_a_guide()
    {
        var run = Crawl();
        var guide = Root + "guide";
        run.Pages.Add(Page(guide, "Car wash near Short North in Columbus"));
        run.Pages.Add(new() { Url = Root + "old", FinalUrl = Stores[1].Url, StatusCode = 301 });
        run.Links.Add(new() { From = guide, To = Root + "old", AnchorText = "Wash here" });
        var plan = Plan(run, Local);
        Assert.Equal("Improve", plan.Decision);
        Assert.Equal(guide, plan.CoverageUrl);
        var link = Assert.Single(plan.Links, l => l.From == guide && l.To == Stores[1].Url);
        Assert.Contains(Root + "old", link.Evidence);
        Assert.Contains("2 Main St", link.Anchor);
        Assert.Contains(plan.Links, l => l.From == Parent && l.To == Stores[0].Url && l.Status == "Existing");
        Assert.Contains(plan.Links, l => l.From == guide && l.To == Stores[2].Url && l.Status == "Missing");
        var other = North with { Id = "east", Name = "East Side" };
        run.Queries[0].Query = "East Side Columbus car wash";
        var east = NeighborhoodPlanner.Build(run, new() { Areas = [North, other],
            LocalEvidence = [Local with { AreaId = other.Id }] }, Stores).Single(p => p.Area == other);
        Assert.Equal(3, east.Overlap[North.Id]);
        Assert.Equal("Defer", east.Decision);
    }

    [Fact]
    public void Existing_area_guide_linking_to_local_stores_prevents_duplicate_creation()
    {
        var run = Crawl();
        run.Pages.Add(Page(Root + "guide", "Short North car washes"));
        run.Links.Add(new() { From = Root + "guide", To = Stores[2].Url });
        Assert.Equal("Improve", Plan(run, Local).Decision);
    }

    [Fact]
    public void Same_named_markets_require_a_qualifier_and_unavailable_links_stay_unknown()
    {
        var run = Crawl();
        var other = North with { Id = "other", Region = "GA", Latitude = 32 };
        var inputs = new NeighborhoodInputs { Areas = [North, other], LocalEvidence = [Local] };
        run.Queries[0].Query = "car wash Short North Columbus";
        Assert.Contains("Unknown", Assert.Single(NeighborhoodPlanner.Build(run, inputs, Stores)).Demand);
        run.Queries[0].Query += " OH";
        Assert.DoesNotContain("Unknown", Assert.Single(NeighborhoodPlanner.Build(run, inputs, Stores)).Demand);
        run.Links.Clear();
        Assert.All(Plan(run, null).Links, l => Assert.Equal("Unknown", l.Status));
    }

    [Fact]
    public void Rejects_wrong_market_or_unavailable_parent_and_ambiguous_local_need()
    {
        var run = Crawl();
        run.Pages[0].Title = "Houston locations";
        Assert.Equal("Defer", Plan(run, Local).Decision);
        run.Pages[0].Title = "Columbus locations";
        run.Pages[0].FinalUrl = Root + "different";
        Assert.Equal("Defer", Plan(run, Local).Decision);
        run.Pages[0].FinalUrl = "";
        run.Pages.Add(Page(Root + "guide", "Short North car washes"));
        Assert.Equal("Defer", Plan(run, Local).Decision);
    }

    [Fact]
    public void Directory_exclusion_is_not_a_store_and_title_coverage_does_not_require_a_captured_address()
    {
        var run = Crawl();
        var sites = new[] { Stores[0] with { Address = "" }, Stores[1], Stores[2],
            Site("directory", reason: "Directory or multiple businesses") with { Url = Parent, Latitude = null } };
        var inputs = new NeighborhoodInputs { Areas = [North], LocalEvidence = [Local] };
        run.Pages[1].Title = "Short North Columbus car wash";
        var plan = Assert.Single(NeighborhoodPlanner.Build(run, inputs, sites));
        Assert.Equal(Parent, plan.ParentUrl);
        Assert.Equal("Improve", plan.Decision);
    }

    [Fact]
    public void Same_city_in_other_regions_requires_parent_market_evidence()
    {
        var run = Crawl();
        var other = North with { Id = "other", Region = "GA", Latitude = 32 };
        var inputs = new NeighborhoodInputs { Areas = [North, other], LocalEvidence = [Local] };
        run.Pages[0].Title = "Columbus GA locations";
        Assert.Equal("Defer", Assert.Single(NeighborhoodPlanner.Build(run, inputs, Stores)).Decision);
    }

    [Theory]
    [InlineData("Columbus news")]
    [InlineData("Columbus stores close for snow")]
    public void News_page_with_store_link_is_not_a_directory(string title)
    {
        var run = Crawl();
        run.Pages[0].Title = title;
        var plan = Plan(run, Local);
        Assert.Equal("Defer", plan.Decision);
        Assert.Empty(plan.ParentUrl);
    }

    [Fact]
    public void Guide_for_another_market_does_not_block_a_distinct_local_guide()
    {
        var run = Crawl();
        var other = North with { Id = "other", City = "Houston", Region = "TX", Latitude = 30 };
        run.Pages.Add(Page(Root + "guide", "Car wash near Short North in Houston"));
        var inputs = new NeighborhoodInputs { Areas = [North, other], LocalEvidence = [Local] };
        var plans = NeighborhoodPlanner.Build(run, inputs, [.. Stores, Site("4", 30)]);
        Assert.Equal("Create", plans.Single(p => p.Area == North).Decision);
        Assert.Equal("Improve", plans.Single(p => p.Area == other).Decision);
    }

    [Fact]
    public void Workbook_links_each_scope_to_every_matched_query_and_back()
    {
        var run = Crawl();
        run.Queries.AddRange([
            new() { Query = "best Short North car wash Columbus", Impressions = 2 },
            new() { Query = "car wash Columbus Short North", Page = Parent, Impressions = 3 },
            new() { Query = "car wash Columbus Short North", Page = Stores[0].Url, Impressions = 1 },
            new() { Query = "car wash Columbus", Impressions = 150 }
        ]);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
        try
        {
            ExcelReport.WriteCopies(run, [path], new() { Areas = [North with { Selected = true }] });
            using var package = new ExcelPackage(new FileInfo(path));
            var area = package.Workbook.Worksheets["Neighborhoods"];
            Assert.Contains("8 impressions", area.Cells["L5"].Text);
            Assert.Contains("4 impressions", area.Cells["L5"].Text);
            var detail = package.Workbook.Worksheets["Neighborhood Queries"];
            Assert.NotNull(detail);
            Assert.Equal(8, detail.Dimension.End.Row);
            Assert.Equal(2, area.Cells.Count(c => c.Formula.Contains("Neighborhood Queries") && c.Formula.Contains("ROW()")));
            for (var i = 0; i < 4; i++)
            {
                var query = run.Queries[i];
                int row = 5 + i;
                Assert.Contains("Neighborhoods", detail.Cells[row, 2].Formula);
                Assert.Equal(query.Page == "" ? "Property only" : "Page attributed", detail.Cells[row, 3].Text);
                Assert.Equal(query.Query, detail.Cells[row, 4].Text);
                Assert.Equal(query.Page, detail.Cells[row, 5].Text);
                Assert.Equal(query.Impressions, detail.Cells[row, 6].GetValue<double>());
                Assert.Equal(North.Id, detail.Cells[row, 10].Text);
                Assert.Contains("2026-11-30", detail.Cells[row, 11].Text);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Workbook_uses_sort_stable_two_way_links_and_keeps_the_full_inventory()
    {
        var run = Crawl();
        for (int i = 1; i <= 3; i++)
            run.Pages[i].Study.Add(new() { Kind = "locationGeo", Values = new()
                { ["latE7"] = (400000000 + i * 100000).ToString(), ["lngE7"] = "-830000000" } });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
        try
        {
            ExcelReport.WriteCopies(run, [path], new() { Areas = [North with { Id = "A*?" },
                North with { Id = "a*?", City = "Canton", Selected = true, Latitude = 42 }] });
            using var package = new ExcelPackage(new FileInfo(path));
            var sheets = package.Workbook.Worksheets;
            Assert.Equal(3, sheets["Store Coverage"].Dimension.End.Row - 1);
            Assert.Contains(sheets["Nearby Stores"].Cells, c => c.Text == "No candidates");
            foreach (var (name, target) in new[] { ("Neighborhoods", "Nearby Stores"), ("Nearby Stores", "Neighborhoods") })
            {
                var sheet = sheets[name];
                Assert.Contains(sheet.Cells, c => c.Text == "A*?");
                var key = sheet.Tables[0].Address.End.Column;
                for (int row = 5; row <= sheet.Dimension.End.Row; row++)
                {
                    var id = sheet.Cells[row, name == "Neighborhoods" ? 20 : 13].Text;
                    Assert.Equal(id == "A*?" ? "1" : "2", sheet.Cells[row, key].Text);
                }
                Assert.Contains(sheet.Cells, c => c.Formula.Contains("ROW()") && c.Formula.Contains(target));
            }
        }
        finally { File.Delete(path); }
    }
}
