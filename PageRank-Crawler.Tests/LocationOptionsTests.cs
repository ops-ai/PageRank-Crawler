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
            ["--locations"], ["--locations","neighborhoods"], ["--locations","bogus"], ["--locations","cities","--locations","off"],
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
