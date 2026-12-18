using OfficeOpenXml;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class LocationOptionsTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);
    private string PathFor(string file) => Path.Combine(dir.FullName, file);

    private async Task<string> Capture()
    {
        const string url = "https://shops.example/south";
        var run = new RunSnapshot
        {
            Host = "shops.example", StartUrl = "https://shops.example/",
            Pages = [new() { Url = url, Canonical = url, StatusCode = 200, Indexable = true,
                Study = [
                    new() { Kind = "location", Values = new() { ["name"] = "Books" } },
                    new() { Kind = "locationGeo", Values = new() { ["latE7"] = "400000000", ["lngE7"] = "-830000000" } },
                    new() { Kind = "address", Values = new() { ["street"] = "1 High St", ["locality"] = "Columbus",
                        ["region"] = "OH", ["countryCode"] = "US" } }
                ] }]
        };
        await RunSnapshotStore.SaveAsync(run, dir.FullName, default, false);
        return PathFor("snapshot.json");
    }

    [Fact]
    public async Task Discovery_persists_map_and_full_keyword_list_for_offline_replay()
    {
        var input = await Capture();
        var run = RunSnapshotStore.Load(input);
        var file = PathFor("terms.txt");
        File.WriteAllLines(file, ["Used books near me", "  Used books Oak Hill  ", "USED BOOKS NEAR ME", ""]);
        run.Keywords = CrawlCommand.ReadKeywords(file);
        var options = ReportOptions.Parse(new(), ["--locations", "neighborhoods", "--keywords", file,
            "--refresh-geography", "--locations-per-area", "2", "--discovery-radius", "4.5"]);
        var prepared = Geography.Prepare(run, options, false, default, (sites, miles, _, refresh, _) =>
        {
            Assert.Single(sites);
            Assert.True(refresh);
            Assert.Equal(4.5, miles);
            return ([new("oh", "Columbus", "OH", "US", "Oak Hill", 40, -83, "map", new(2026, 1, 1))], "map test");
        });
        Assert.True(Assert.Single(prepared.Areas).Imported);
        await RunSnapshotStore.SaveAsync(run, dir.FullName, default, false);
        File.Delete(file);
        var before = File.ReadAllBytes(input);
        var saved = RunSnapshotStore.Load(input);
        Assert.Equal(new[] { "Used books near me", "Used books Oak Hill" }, saved.Keywords);
        var offline = ReportOptions.Parse(new(), ["--locations", "neighborhoods"]);
        var replay = Geography.Prepare(saved, offline, true, default, (_, _, _, _, _) => throw new Exception("Network"));
        Assert.Equal(2, replay.LocationCount);
        Assert.Equal(4.5, replay.RadiusMiles);
        Assert.Equal("oh", Assert.Single(replay.Areas).Id);
        Assert.Throws<ArgumentException>(() => Geography.Prepare(saved, offline with { Radius = 6 }, true, default));
        var output = PathFor("local.xlsx");
        ReportCommand.Run(new(), [input, output, "--locations", "neighborhoods"]);
        using var book = new ExcelPackage(new FileInfo(output));
        var sheet = book.Workbook.Worksheets["Neighborhoods"];
        Assert.Equal("Oak Hill", sheet.Cells["A5"].Text);
        Assert.Contains("Used books Oak Hill", sheet.Cells["E5"].Text);
        Assert.Equal(before, File.ReadAllBytes(input));
    }

    [Fact]
    public async Task Archived_replay_keeps_manual_and_excluded_places_after_override_file_is_removed()
    {
        var input = await Capture();
        var run = RunSnapshotStore.Load(input);
        var file = PathFor("areas.json");
        File.WriteAllText(file, """
            {"version":1,"excluded":["skip"],"manual":[{"id":"local","city":"Columbus","region":"OH",
              "country":"US","name":"South","latitude":40,"longitude":-83,"source":"survey","asOf":"2026-01-01"}]}
            """);
        Geography.Prepare(run, new(LocationMode.Neighborhoods, file), false, default, (_, _, _, _, _) =>
            ([new("skip","Columbus","OH","US","North",40,-83,"map",new(2026,1,2))], "map"));
        await RunSnapshotStore.SaveAsync(run, dir.FullName, default, false);
        File.Delete(file);
        var replay = Geography.Prepare(RunSnapshotStore.Load(input), new(LocationMode.Neighborhoods), true, default);
        var place = Assert.Single(replay.Areas);
        Assert.Equal("local", place.Id);
        Assert.True(place.Manual);
    }

    [Fact]
    public async Task Missing_geography_is_visible_and_does_not_hide_cancellation()
    {
        var run = RunSnapshotStore.Load(await Capture());
        var options = new ReportOptions(LocationMode.Neighborhoods);
        var result = Geography.Prepare(run, options, false, default, (_, _, _, _, _) => throw new HttpRequestException());
        Assert.Contains("unavailable", result.DiscoveryNote);
        Assert.Null(run.DiscoveredAreas);
        Assert.Throws<OperationCanceledException>(() =>
            Geography.Prepare(run, options, false, default, (_, _, _, _, _) => throw new OperationCanceledException()));
        Assert.Empty(Geography.Prepare(run, options with { Mode = LocationMode.Cities }, false, default,
            (_, _, _, _, _) => throw new Exception("Network")).Areas);
    }

    [Fact]
    public void Overrides_merge_select_and_exclude_discovered_ids()
    {
        var file = PathFor("areas.json");
        File.WriteAllText(file, """
            {"version":1, "selected":["map"], "excluded":["skip"],
             "manual":[{"id":"local","city":"Columbus","region":"OH","country":"US","name":"South",
              "latitude":40.1,"longitude":-83,"source":"survey","asOf":"2026-01-01"}]}
            """);
        NeighborhoodArea[] points =
        [
            new("map","COLUMBUS","OH","US","South",40,-83,"map",new(2026,1,2)),
            new("skip","Columbus","OH","US","North",40,-83,"map",new(2026,1,2))
        ];
        var merged = NeighborhoodInputs.Load(file, discovered: points);
        var area = Assert.Single(merged.Areas);
        Assert.True(area.Manual && area.Selected);
        Assert.Equal(40.1, area.Latitude);
        Assert.False(area.CoordinateConflict);
        Assert.Contains("survey", area.Source);
        File.WriteAllText(file, """{"version":1,"selected":["map"],"excluded":["map"]}""");
        Assert.Throws<InvalidDataException>(() => NeighborhoodInputs.Load(file, discovered: points));
    }

    [Theory]
    [InlineData("--locations-per-area", "0")]
    [InlineData("--discovery-radius", "NaN")]
    [InlineData("--discovery-radius", "-1")]
    [InlineData("--discovery-radius", "0")]
    [InlineData("--refresh-geography", "--refresh-geography")]
    public void Invalid_geography_options_fail_before_fetching(string flag, string value) =>
        Assert.Throws<ArgumentException>(() => ReportOptions.Parse(new(), ["--locations", "neighborhoods", flag, value]));

    [Fact]
    public async Task Modes_can_reuse_one_capture_without_loading_unrelated_files()
    {
        var input = await Capture();
        var before = File.ReadAllBytes(input);
        var output = PathFor("workbook.xlsx");
        var inventory = PathFor("areas.json");
        var config = new AppConfig();
        string[] Export(params string[] args)
        {
            ReportCommand.Run(config, [input, output, .. args]);
            using var book = new ExcelPackage(new FileInfo(output));
            var sheets = book.Workbook.Worksheets;
            Assert.Equal(new[] { "Fix First", "Needs Review", "Affected Pages", "Crawl Summary", "PageRank" },
                sheets.Take(5).Select(s => s.Name));
            Assert.Contains(sheets, s => s.Name == "Finding History");
            if (!sheets.Any(s => s.Name == "Neighborhoods"))
                Assert.DoesNotContain(sheets["Crawl Summary"].Cells, c => c.Text.Contains("neighborhood", StringComparison.OrdinalIgnoreCase));
            return sheets.Select(s => s.Name).ToArray();
        }
        Assert.DoesNotContain("Store Coverage", Export());
        config.Crawl.NeighborhoodFile = inventory; // does not exist yet
        var off = Export("--locations", "off");
        Assert.DoesNotContain("Store Coverage", off);
        Assert.DoesNotContain("Cities", off);
        var cities = Export("--locations", "cities");
        Assert.Contains("Cities", cities);
        Assert.Contains("City Locations", cities);
        Assert.Contains("Store Coverage", cities);
        Assert.DoesNotContain("Nearby Stores", cities);

        File.WriteAllText(inventory, """
            {"version":1,"areas":[{"id":"south","city":"Columbus","region":"OH","country":"US",
            "name":"South","latitude":40,"longitude":-83,"source":"survey","asOf":"2026-01-01"}]}
            """);
        Assert.Contains("Neighborhoods", Export());
        config.Crawl.LocationMode = "cities";
        Assert.Contains("Cities", Export());
        Assert.Contains("Nearby Stores", Export("--neighborhoods", inventory));
        Assert.Contains("Neighborhoods", Export("--locations", "neighborhoods"));
        Assert.Equal(before, File.ReadAllBytes(input));
    }

    [Fact]
    public async Task Invalid_selection_fails_before_writing_or_starting_a_crawl()
    {
        var input = await Capture();
        var output = PathFor("workbook.xlsx");
        File.WriteAllText(output, "previous");
        foreach (var flags in new string[][] {
            ["--locations"], ["--locations","bogus"], ["--locations","cities","--refresh-geography"], ["--locations","cities","--locations","off"],
            ["--neighborhoods","example.json","--locations","cities"], ["--csv","example"] })
            Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output, .. flags]));
        Assert.Equal("previous", File.ReadAllText(output));
        foreach (var args in new string[][] { ["crawl", "https://"], ["https://"], ["gsc"] })
            Assert.Equal(1, await Program.DispatchAsync([.. args, "--locations", "bogus"], default));
    }

    [Theory]
    [InlineData("--csv","export","--locations","cities")]
    [InlineData("--locations","cities","--csv","export")]
    public void Gsc_accepts_location_selection_on_either_side_of_csv(params string[] args)
    {
        var options = ReportOptions.Parse(new(), args, allowCsv: true);
        Assert.Equal(LocationMode.Cities, options.Mode);
        Assert.Equal("export", options.Csv);
    }
}
