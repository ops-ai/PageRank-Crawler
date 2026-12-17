using OfficeOpenXml;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class CityPlannerTests
{
    private static SnapshotPage Page(string path, string title) => new()
    {
        Url = ReportFixtures.Site + "/" + path, Canonical = ReportFixtures.Site + "/" + path,
        StatusCode = 200, Indexable = true, Title = title
    };

    private static EvidenceRecord Address(string street, string city, string region, string country) =>
        new() { Kind = "address", Source = "raw", Values = new()
            { ["street"] = street, ["locality"] = city, ["region"] = region, ["countryCode"] = country } };

    private static SnapshotPage Branch(string id, string city = "Oak Hill", string region = "NS", string country = "CA")
    {
        var page = Page(id, "Oak Hill Locations");
        page.Study.Add(new() { Kind = "location", Source = "raw", Values = new() { ["name"] = "Library" } });
        page.Study.Add(Address(id + " Main", city, region, country));
        return page;
    }

    private static IReadOnlyList<StoreSite> Sites(RunSnapshot run) => StoreCoverage.Build(run, new(), cities: true);

    [Fact]
    public void Local_terms_and_queries_require_a_distinct_market_and_a_saved_topic()
    {
        var run = ReportFixtures.Run();
        run.Pages.AddRange([Branch("1", "Columbus", "OH", "US"), Branch("2", "Columbus", "GA", "US")]);
        run.Keywords = ["bicycle repair near me", "rental Columbus Ohio", "library Columbus"];
        run.GscImported = true;
        run.Queries = [
            new() { Query = "rental Columbus OH", Clicks = 1 },
            new() { Query = "bicycle repair Columbus OH", Impressions = 2, Page = run.Pages[0].Url },
            new() { Query = "bicycle repair Columbus", Impressions = 100 },
            new() { Query = "rental Columbus GA", Clicks = 1 },
            new() { Query = "Columbus GA", Clicks = 1 },
            new() { Query = "bicycle repair Columbus GA OH", Clicks = 1 }
        ];
        var plans = CityPlanner.Build(run, Sites(run));
        var ohio = Assert.Single(plans, p => p.Market.Region == "OH").Intent;
        Assert.Equal(["rental Columbus Ohio"], ohio.Targets!);
        Assert.Equal([run.Queries[0], run.Queries[1]], ohio.Queries);
        Assert.Equal("High", ohio.Opportunity);
        var georgia = Assert.Single(plans, p => p.Market.Region == "GA").Intent;
        Assert.Empty(georgia.Queries!);
        Assert.Empty(georgia.Targets!);
        Assert.Equal("Low", georgia.Opportunity);
        Assert.Equal(["bicycle repair near columbus ga"], georgia.Suggestions!);
        Assert.Equal("/locations/us/ga/columbus/", georgia.SuggestedUrl);
    }

    [Fact]
    public void Substrings_and_distinct_markets_cannot_borrow_another_citys_target()
    {
        var run = ReportFixtures.Run();
        run.Pages.AddRange([Branch("1", "York", "PA", "US"), Branch("2", "New York", "NY", "US")]);
        run.Keywords = ["book shops near me", "New York NY books", "York New York books"];
        run.GscImported = true;
        run.Queries = [
            new() { Query = "books New York NY", Clicks = 1 },
            new() { Query = "book shops New York and York", Impressions = 100 },
            new() { Query = "New York", Impressions = 500 }
        ];
        var plans = CityPlanner.Build(run, Sites(run));
        var ny = Assert.Single(plans, p => p.Market.Region == "NY").Intent;
        Assert.Equal(["New York NY books"], ny.Targets!);
        Assert.Equal([run.Queries[0]], ny.Queries);
        var pa = Assert.Single(plans, p => p.Market.Region == "PA").Intent;
        Assert.Empty(pa.Targets!);
        Assert.Empty(pa.Queries!);
    }

    [Fact]
    public void Uses_only_unambiguous_structured_markets_without_requiring_coordinates()
    {
        var run = ReportFixtures.Run();
        var valid = Branch("1");
        valid.Study.Add(Address("1 Main", "  OAK   hill ", "ns ", "ca"));
        var conflict = Branch("2");
        conflict.Study.Add(Address("2 Main", "Oak Hill", "ON", "CA"));
        var corporate = Branch("3");
        corporate.Study.Add(new() { Kind = "entity", Values = new() { ["type"] = "Organization" } });
        var freeform = Branch("4");
        freeform.Study.RemoveAll(r => r.Kind == "address");
        freeform.Study.Add(new() { Kind = "location", Values = new() { ["address"] = "4 Main, Oak Hill, NS, CA" } });
        run.Pages.AddRange([valid, conflict, corporate, freeform, Branch("5", ""), Branch("6", region: " "), Branch("7", country: "")]);
        var sites = Sites(run);
        Assert.Equal(valid.Url, Assert.Single(sites, s => s.Eligible).Url);
        Assert.Contains(sites, s => s.Url == conflict.Url && s.Reason.Contains("Conflicting city"));
        Assert.Contains(sites, s => s.Url == corporate.Url && s.Reason.Contains("Organization"));
        Assert.Equal(4, sites.Count(s => s.Reason.Contains("Missing structured")));
        Assert.Empty(Assert.Single(CityPlanner.Build(run, sites)).Held);
        Assert.DoesNotContain(StoreCoverage.Build(run, new()), s => s.Eligible);
    }

    [Fact]
    public void Separates_markets_counts_distinct_locations_and_preserves_holds()
    {
        var run = ReportFixtures.Run();
        var closed = Branch("5");
        closed.H1 = "Temporarily closed";
        var alias = Branch("6");
        alias.Canonical = ReportFixtures.Site + "/1";
        alias.Study.RemoveAll(r => r.Kind == "address");
        alias.Study.Add(Address("1 Main", "Oak Hill", "NS", "CA"));
        var unsafePage = Branch("7");
        unsafePage.Url = unsafePage.Canonical = "https://other.test/7";
        var unindexed = Branch("8");
        unindexed.Indexable = false;
        var ambiguous = Branch("9");
        var other = Branch("9");
        other.Url = other.Canonical = ReportFixtures.Site + "/other";
        run.Pages.AddRange([Branch("1"), Branch("2", " OAK  hill "), Branch("3"), Branch("4"), closed,
            alias, unsafePage, unindexed, ambiguous, other, Branch("10", region: "ON"), Branch("11", country: "US")]);
        var plans = CityPlanner.Build(run, Sites(run));
        Assert.Equal(3, plans.Count);
        var plan = Assert.Single(plans, p => p.Market.Region == "NS" && p.Market.Country == "CA");
        Assert.Equal(4, plan.Locations.Count);
        Assert.Equal(6, plan.Held.Count);
        Assert.Empty(plan.Directories);
        Assert.All(plan.Links, l => Assert.Equal("Unknown", l.Status));
    }

    [Fact]
    public void Resolves_only_qualified_directory_titles_and_reports_saved_link_evidence()
    {
        var run = ReportFixtures.Run();
        var first = Branch("1");
        var second = Branch("2");
        var directory = Page("oak", "Branches in Oak Hill, NS");
        var empty = Page("empty", "Oak Hill NS Locations");
        var bad = Page("bad", "Oak Hill NS Locations");
        bad.Canonical = directory.Url;
        run.Pages.AddRange([first, second, Branch("3", region: "ON"), directory, empty, bad,
            Page("unqualified", "Oak Hill Locations"), Page("other", "New Oak Hills Locations"),
            Page("news", "New locations in Oak Hill, NS announced today")]);
        run.Links.Add(new() { From = directory.Url, To = first.Url, AnchorText = "Library one" });
        var plans = CityPlanner.Build(run, Sites(run));
        var ns = Assert.Single(plans, p => p.Market.Region == "NS");
        Assert.Equal(2, ns.Directories.Count);
        Assert.Contains(ns.Links, l => l.From == directory.Url && l.To == first.Url && l.Status == "Existing");
        Assert.Contains(ns.Links, l => l.From == directory.Url && l.To == second.Url && l.Status == "Missing");
        Assert.Equal(2, ns.Links.Count(l => l.From == empty.Url && l.Status == "Unknown"));
        Assert.Empty(Assert.Single(plans, p => p.Market.Region == "ON").Directories);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Organization_markup_does_not_hide_a_directory_or_turn_held_branches_into_sources(bool withAddress)
    {
        var run = ReportFixtures.Run();
        var branch = Branch("1");
        var directory = Page("dir", "Oak Hill Locations");
        var owned = Page("owned", "Oak Hill Locations");
        var held = Branch("closed");
        held.H1 = "Temporarily closed";
        foreach (var page in new[] { directory, owned, held })
        {
            PublisherAnalysis.Analyze(page, new(), [EvidenceRecord.At("schema.Organization", "org", "raw")], null);
            run.Links.Add(new() { From = page.Url, To = branch.Url });
        }
        if (withAddress) directory.Study.Add(Address("Corporate address", "Port", "NS", "CA"));
        owned.Study.Add(new() { Kind = "owner", Values = new() { ["locationId"] = "A", ["active"] = "false" } });
        run.Pages.AddRange([branch, directory, owned, held]);

        var plan = Assert.Single(CityPlanner.Build(run, Sites(run)));
        Assert.Equal(branch.Url, Assert.Single(plan.Locations).Url);
        Assert.Same(directory, Assert.Single(plan.Directories));
        Assert.Equal("Existing", Assert.Single(plan.Links).Status);
    }

    [Fact]
    public void Closure_news_is_possible_local_coverage_only_even_with_outgoing_links()
    {
        var run = ReportFixtures.Run();
        var news = Page("news", "Company closes two stores in Oak Hill, NS");
        run.Pages.AddRange([Branch("1"), news]);
        run.Links.Add(new() { From = news.Url, To = run.StartUrl });

        var plan = Assert.Single(CityPlanner.Build(run, Sites(run)));
        Assert.Empty(plan.Directories);
        Assert.Same(news, Assert.Single(plan.LocalPages));
        Assert.Equal("Unknown", Assert.Single(plan.Links).Status);
    }

    [Fact]
    public void Disambiguates_countries_and_keeps_possible_local_pages_separate_from_directories()
    {
        var run = ReportFixtures.Run();
        var branch = Branch("1");
        var directory = Page("dir", "Locations: Library - Oak Hill, NS, CA");
        directory.H1 = "Oak Hill Locations";
        var legacy = Page("old", "Oak Hill, NS, CA Locations");
        legacy.StatusCode = 301;
        legacy.FinalUrl = branch.Url;
        var local = Page("local", "Reading rooms in Oak Hill, NS, CA | Library");
        var mixed = Page("mixed", "Oak Hill, NS, CA Locations");
        mixed.H1 = "Oak Hill, NS, US Locations";
        run.Pages.AddRange([branch, Branch("2", country: "US"), directory, legacy, local, mixed,
            Page("ambiguous", "Oak Hill, NS Locations"), Page("other", "North Oak Hill, NS, CA Locations")]);
        run.Links.Add(new() { From = directory.Url, To = legacy.Url });
        var plans = CityPlanner.Build(run, Sites(run));
        var ca = Assert.Single(plans, p => p.Market.Country == "CA");
        Assert.Same(directory, Assert.Single(ca.Directories));
        Assert.Same(local, Assert.Single(ca.LocalPages));
        Assert.Equal("Redirect", Assert.Single(ca.Links).Status);
        var us = Assert.Single(plans, p => p.Market.Country == "US");
        Assert.Empty(us.Directories);
        Assert.Empty(us.LocalPages);
    }

    [Fact]
    public void Visible_tables_link_across_continuations_and_empty_runs_explain_next_steps()
    {
        ExcelPackage.License.SetNonCommercialOrganization("PageRank-Crawler");
        var run = ReportFixtures.Run();
        using var empty = new ExcelPackage();
        CitySheets.Write(empty, run, Sites(run), 1);
        Assert.Contains("No ", empty.Workbook.Worksheets["Cities"].Cells["A2"].Text);
        Assert.Contains("No ", empty.Workbook.Worksheets["City Locations"].Cells["A2"].Text);

        run.Pages.AddRange([Branch("1"), Branch("2"), Branch("3", "Port")]);
        using var package = new ExcelPackage();
        CitySheets.Write(package, run, Sites(run), 1);
        using var saved = new ExcelPackage(new MemoryStream(package.GetAsByteArray()));
        var sheets = saved.Workbook.Worksheets;
        Assert.Equal(5, sheets.Count);
        Assert.All(sheets, sheet =>
        {
            Assert.Equal(eWorkSheetHidden.Visible, sheet.Hidden);
            Assert.True(Assert.Single(sheet.Tables).ShowFilter);
            Assert.NotNull(sheet.Cells["D1"].Hyperlink);
        });
        Assert.Contains(sheets["Cities 2"].Cells, c => c.Formula.Contains("'City Locations 3'"));
        Assert.Contains(sheets["City Locations 2"].Cells, c => c.Formula.Contains("'Cities'"));
        Assert.Contains(sheets["City Locations 3"].Cells, c => c.Formula.Contains("'Cities 2'"));
    }
}
