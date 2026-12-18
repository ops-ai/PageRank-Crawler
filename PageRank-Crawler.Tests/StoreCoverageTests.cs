using OfficeOpenXml;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Tests;

public sealed class StoreCoverageTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    public void Dispose() => folder.Delete(true);

    private const string Root = "https://stores.example/";
    private static readonly DateTimeOffset Date = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
    private static RunSnapshot Snapshot(params SnapshotPage[] pages) =>
        new() { StartUrl = Root, Host = "stores.example", CrawledAt = Date, Pages = [.. pages] };

    private static EvidenceRecord Geo(string lat, string source = "raw") =>
        new() { Kind = "locationGeo", Source = source, Values = new() { ["latE7"] = lat, ["lngE7"] = "-830000000" } };

    private static SnapshotPage Page(string path, string? id = null, string lat = "400000000", string brand = "Blue")
    {
        var page = new SnapshotPage
        {
            Url = Root + path, Canonical = Root + path, Indexable = true, StatusCode = 200,
            Study = [Geo(lat), new() { Kind = "location", Source = "raw", Values = new() { ["name"] = brand } }]
        };
        if (id != null) page.Study.Add(new() { Kind = "owner", Source = "Roster", Values = new()
            { ["locationId"] = id, ["brandId"] = brand, ["active"] = "true" } });
        return page;
    }

    [Fact]
    public void Duplicate_representations_count_once_and_conflicts_are_held()
    {
        var first = Page("a", "1");
        first.Study.Add(Geo("400000000", "rendered"));
        var directory = Page("directory");
        directory.Study.Add(new() { Kind = "location", Values = new() { ["name"] = "Red" } });
        var soon = Page("soon", "3", "420000000");
        soon.H1 = "Location Coming Soon!";
        var conflict = Page("conflict", "4", "430000000");
        conflict.Study.Add(Geo("431000000", "rendered"));
        var run = Snapshot(first, Page("alias", "1"), Page("b", null, "410000000", "Red"), directory,
            soon, conflict, Page("invalid", "5", "910000000"), Page("closed", "6", "440000000"));
        run.Visibility = new();
        run.Visibility.Add(2, "6 | ref | " + Root + "closed", Date, VisibilityReport.Missing,
            "Roster + profile", "Profile status unknown; expected open False; closure 11/30/2026");
        var sites = StoreCoverage.Build(run, new());

        Assert.Equal(2, sites.Count(s => s.Eligible));
        Assert.Contains(sites, s => s.Reason == "Coming soon");
        Assert.Contains(sites, s => s.Id == "1" && s.Eligible && s.Latitude == 40 && s.Source.Contains("rendered"));
        Assert.Contains(sites, s => s.Brand == "Red" && s.Eligible && s.Source.Contains("Crawl only"));
        Assert.Contains(sites, s => s.Reason.Contains("multiple businesses"));
        Assert.Contains(sites, s => s.Id == "4" && s.Reason.Contains("Conflicting coordinates"));
        Assert.Contains(sites, s => s.Id == "5" && s.Reason.Contains("Invalid coordinates"));
        Assert.Contains(sites, s => s.Id == "6" && s.Reason.Contains("Closed"));
    }

    [Fact]
    public void Holds_ambiguous_identities_and_carries_closures_across_urls()
    {
        var run = Snapshot(Page("a", "1"), Page("b", "2"), Page("c", "3", "390000000"));
        run.Visibility = new();
        run.Visibility.Add(2, "3 | ref | " + Root + "old", Date, VisibilityReport.Context,
            "Profile", "Profile status temporarily closed; expected open unknown");
        var sites = StoreCoverage.Build(run, new());
        Assert.DoesNotContain(sites, s => s.Eligible);
        Assert.Contains(sites, s => s.Id == "1" && s.Reason.Contains("Ambiguous"));
        Assert.Contains(sites, s => s.Id == "3" && s.Url.EndsWith("/c") && s.Reason.Contains("Closed"));
    }

    [Fact]
    public void Closure_follows_an_internal_canonical_even_when_the_alias_lacks_geo()
    {
        var alias = Page("old", "1");
        alias.Canonical = Root + "new";
        alias.Study.RemoveAll(r => r.Kind == "locationGeo");
        var run = Snapshot(alias, Page("new"));
        run.Visibility = new();
        run.Visibility.Add(2, "1 | ref | " + alias.Url, Date, VisibilityReport.Missing,
            "Profile", "Profile status temporarily closed; expected open unknown");
        var sites = StoreCoverage.Build(run, new());
        Assert.Contains(sites, s => s.Url == alias.Canonical && s.Id == "1" && s.Reason.Contains("Closed"));
        Assert.DoesNotContain(sites, s => s.Eligible);
    }

    [Fact]
    public void Contradictory_ids_hold_both_sides_of_a_join()
    {
        var run = Snapshot(Page("one", "A"), Page("two", "B", "410000000"));
        run.Visibility = new();
        run.Visibility.Add(2, "A | ref | " + Root + "two", Date, VisibilityReport.Context,
            "Profile", "Profile status open; expected open True");
        Assert.All(StoreCoverage.Build(run, new()), s => Assert.Contains("Ambiguous", s.Reason));
    }

    private static EvidenceRecord Address(string street) =>
        new() { Kind = "address", Source = "raw", Values = new() { ["street"] = street } };

    [Fact]
    public void Inactive_missing_page_holds_a_crawl_only_address_match()
    {
        var inputs = NeighborhoodInputs.Load(Save("file", $$"""{"version":1,"stores":[{{Store}}]}"""));
        var page = Page("elsewhere");
        page.Study.Add(Address("1   WEST"));
        var sites = StoreCoverage.Build(Snapshot(page), inputs);
        Assert.DoesNotContain(sites, s => s.Eligible);
        Assert.Contains(sites, s => s.Url == page.Url && s.Reason.Contains("Ambiguous"));
        Assert.Contains(sites, s => s.Id == "a" && s.Reason.Contains("Inactive") && s.Reason.Contains("Missing page"));
    }

    [Fact]
    public void Contradictory_inventory_and_publisher_addresses_are_visible_and_held()
    {
        var inputs = NeighborhoodInputs.Load(Save("file", $$"""{"version":1,"stores":[{{Store.Replace("false","true")}}]}"""));
        var page = Page("a");
        page.Study.Add(Address("2 East"));
        var site = Assert.Single(StoreCoverage.Build(Snapshot(page), inputs));
        Assert.False(site.Eligible);
        Assert.Contains("Conflicting addresses", site.Reason);
        Assert.Contains("1 West", site.Address);
        Assert.Contains("2 East", site.Address);
    }

    [Fact]
    public void Verified_brand_id_follows_the_canonical_join_independently_of_display_names()
    {
        var alias = Page("old", "1", brand: "blue-01");
        alias.Canonical = Root + "new";
        var sites = StoreCoverage.Build(Snapshot(alias, Page("new", brand: "Blue Wash")), new());
        var target = Assert.Single(sites, s => s.Eligible);
        Assert.Equal(alias.Canonical, target.Url);
        Assert.Equal("blue-01", target.Brand);
        Assert.Equal("1", target.Id);

        var conflict = StoreCoverage.Build(Snapshot(alias, Page("new", "1", brand: "red-02")), new());
        Assert.All(conflict, s => Assert.Contains("Conflicting brands", s.Reason));
    }

    [Theory]
    [InlineData("red-02", "1 West", "Conflicting brands")]
    [InlineData("blue-01", "2 East", "Conflicting addresses")]
    public void Point_join_rechecks_evidence_from_a_non_geocoded_alias(string brand, string address, string hold)
    {
        var alias = Page("alias", "A", brand: "blue-01");
        alias.Study.RemoveAll(r => r.Kind == "locationGeo");
        alias.Study.Add(Address("1 West"));
        var canonical = Page("canonical", brand: "Blue Wash");
        alias.Canonical = canonical.Url;
        var third = Page("third");
        third.Study.Add(new() { Kind = "owner", Values = new() { ["brandId"] = brand } });
        third.Study.Add(Address(address));

        var sites = StoreCoverage.Build(Snapshot(alias, canonical, third), new());

        Assert.Equal(3, sites.Count);
        Assert.DoesNotContain(sites, s => s.Eligible);
        Assert.All(sites, s => Assert.Contains(hold, s.Reason));
    }

    [Fact]
    public void Requires_internal_indexable_self_canonical_success()
    {
        var p = Page("a");
        bool Eligible() => Assert.Single(StoreCoverage.Build(Snapshot(p), new())).Eligible;
        Assert.True(Eligible());
        p.StatusCode = 301;
        Assert.False(Eligible());
        p.StatusCode = 200;
        p.Indexable = false;
        Assert.False(Eligible());
        p.Indexable = true;
        p.Canonical = Root;
        Assert.False(Eligible());
        foreach (var url in new[] { "https://outside.example/", "https://u@stores.example/", Root + "#frag" })
        {
            p.Url = p.Canonical = url;
            Assert.False(Eligible());
        }
    }

    private string Save(string name, string json)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, json);
        return path;
    }

    private const string Area = """
        {"id":"a","city":"Town","region":"OH","country":"US","name":"North Park",
         "latitude":40,"longitude":-83,"source":"City","asOf":"2026-12-01"}
        """;
    private const string Store = """
        {"locationId":"a","brandId":"Blue","url":"https://stores.example/a","address":"1 West",
         "active":false,"observedAt":"2026-12-01T00:00:00Z","source":"Operations"}
        """;

    [Fact]
    public void Place_merge_preserves_manual_selection_market_provenance_and_conflict()
    {
        var other = Area.Replace("\"a\"", "\"b\"").Replace("Town", "West");
        var manual = Area.Replace("\"a\"", "\"c\"").Replace("North Park", "north  PARK")
            .Replace("40", "41").Replace("City", "Editor");
        var inputs = NeighborhoodInputs.Load(Save("file", $$"""
            {"version":1,"areas":[{{Area}},{{other}}],"manual":[{{manual}}],"selected":["c"]}
            """));
        Assert.Equal(2, inputs.Areas.Count);
        var area = Assert.Single(inputs.Areas, a => a.Id == "a");
        Assert.True(area.Manual && area.Selected && area.Imported && area.CoordinateConflict);
        Assert.Contains("Editor", area.Source);
        Assert.Contains("City", area.Source);
    }

    [Fact]
    public void Owner_file_holds_inactive_and_missing_and_conflicting_ids()
    {
        var missing = Store.Replace("\"a\"", "\"b\"").Replace("/a\"", "/b\"").Replace("West", "East");
        var inputs = NeighborhoodInputs.Load(Save("file", $$"""{"version":1,"stores":[{{Store}},{{missing}}]}"""));
        var sites = StoreCoverage.Build(Snapshot(Page("a")), inputs);
        Assert.Contains(sites, s => s.Id == "a" && s.Reason.Contains("Inactive") && s.Source.Contains("Operations"));
        Assert.Contains(sites, s => s.Id == "b" && s.Reason.Contains("Missing page"));
        Assert.DoesNotContain(StoreCoverage.Build(Snapshot(Page("a", "other"), Page("another", "a", "410000000")), inputs),
            s => s.Eligible);
    }

    [Fact]
    public void Invalid_input_fails_with_field_context()
    {
        foreach (var (from, to, field) in new[] { ("40", "91", "latitude"), ("-83", "1e400", "longitude"),
                 ("City", " ", "source"), ("2026-12-01", "yesterday", "asOf") })
            Assert.Contains(field, Assert.Throws<InvalidDataException>(() =>
                NeighborhoodInputs.Load(Save("file", $$"""{"version":1,"areas":[{{Area.Replace(from, to)}}]}"""))).Message);
        Assert.Throws<InvalidDataException>(() => NeighborhoodInputs.Load(Save("file",
            $$"""{"version":1,"areas":[{{Area}},{{Area.Replace("Town","West")}}]}""")));
        Assert.Throws<InvalidDataException>(() => NeighborhoodInputs.Load(Save("file",
            $$"""{"version":1,"stores":[{{Store}},{{Store.Replace("/a\"", "/b\"")}}]}""")));
    }

    [Fact]
    public void Replay_overrides_config_and_protects_outputs_and_inputs()
    {
        var snapshot = Save("snapshot.json", """{"startUrl":"https://stores.example/"}""");
        var output = Save("report.xlsx", "original");
        var bad = Save("bad.json", $$"""
            {"version":1,"areas":[{{Area}}],"localEvidence":[{"areaId":"a","source":"Owner","asOf":"2026-12-01",
              "difference":"Public parking","parentUrl":"https://outside.example/"}]}
            """);
        var config = new Configuration.AppConfig();
        config.Crawl.NeighborhoodFile = bad;
        Assert.Contains("parentUrl", Assert.Throws<InvalidDataException>(() => ReportCommand.Run(config, [snapshot, output])).Message);
        Assert.Equal("original", File.ReadAllText(output));
        var good = Save("good.xlsx", $$"""{"version":1,"stores":[{{Store}}]}""");
        Assert.Throws<ArgumentException>(() => ReportCommand.Run(config, [snapshot, good, "--neighborhoods", good]));
        ReportCommand.Run(config, [snapshot, output, "--neighborhoods", good]);
        using var workbook = new ExcelPackage(new FileInfo(output));
        Assert.Contains(workbook.Workbook.Worksheets["Store Coverage"].Cells, c => c.Text.Contains("Missing page"));
    }
}
