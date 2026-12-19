using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OfficeOpenXml;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class ReportCommandTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pagerank-replay-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string FilePath(string name) => Path.Combine(_directory.FullName, name);

    [Fact]
    public async Task Invalid_profiles_fail_before_any_crawl_import_or_replay()
    {
        var config = new AppConfig { Crawl = new() { AnalysisProfile = "limited", RunsDirectory = _directory.FullName } };
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            CrawlCommand.RunAsync(config, NullLogger.Instance, "https://"));
        Assert.Contains("--profile", error.Message);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            GscCommand.RunAsync(config, NullLogger.Instance, ["--profile", "0"], default));
        foreach (var args in new string[][] { [], ["--profile"], ["--profile", "quick", "--profile", "full"], ["--profile", "fast"] })
            Assert.Throws<ArgumentException>(() => ReportCommand.Run(config, [FilePath("missing.json"), FilePath("out.xlsx"), .. args]));
        Assert.Empty(_directory.GetFileSystemInfos());
        Assert.Contains("--profile standard", ReportOptions.Parse(config.Crawl, ["--profile", "Standard"]).ReplayFlags);
    }

    [Fact]
    public async Task Standard_keeps_audit_topics_and_optional_plans_and_skips_only_the_simulation_pair()
    {
        await RunSnapshotStore.SaveAsync(ReportFixtures.Login(), _directory.FullName, default, false);
        var input = FilePath("snapshot.json");
        var plan = FilePath("plan.json");
        File.WriteAllText(plan, """{"targets":{"login":"https://example.test/login"}}""");
        string[] Export(string profile, params string[] flags)
        {
            var output = FilePath(profile + ".xlsx");
            ReportCommand.Run(new(), [input, output, "--locations", "cities", "--search-plan", plan, "--baseline", input, .. flags]);
            using var book = new ExcelPackage(new FileInfo(output));
            var sheets = book.Workbook.Worksheets;
            Assert.Contains(sheets["Crawl Summary"].Cells, c => c.Text == profile);
            foreach (var sheet in sheets.Where(s => s.Name != "Crawl Summary"))
                Assert.Contains(sheet.Cells, c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'Crawl Summary'!A1" });
            return sheets.Select(s => s.Name).ToArray();
        }

        var full = Export("full");
        var standard = Export("standard", "--profile", "standard");
        Assert.Contains("Link Opportunities", full);
        Assert.Contains("Authority Simulation", full);
        foreach (var tab in new[] { "Topic Clusters", "Topic Authority", "Negative Signals", "Finding History",
            "PageRank", "Fix First", "Search Targets", "Launch Checks", "Cities" })
            Assert.Contains(tab, standard);
        Assert.Equal(full.Where(n => n is not ("Link Opportunities" or "Authority Simulation")), standard);
        var quick = Export("quick", "--profile", "quick");
        Assert.Equal(new[] { "Crawl Summary", "Page Stats", "Issue Detail" }, quick);
    }

    [Fact]
    public void Quick_preserves_long_text_and_contents_links_when_tables_split()
    {
        var run = ReportFixtures.Login();
        run.Issues[0].Detail = new string('x', 40000);
        var output = FilePath("quick.xlsx");
        ExcelReport.WriteCopies(run, [output], new() { Search = new() { Profile = AnalysisProfile.Quick } },
            dataRowsPerSheet: 3);
        using var book = new ExcelPackage(new FileInfo(output));
        var sheets = book.Workbook.Worksheets;
        Assert.NotNull(sheets["Issue Detail 4"]);
        Assert.NotNull(sheets["Page Stats 2"]);
        Assert.NotNull(sheets["Long Text"]);
        Assert.Equal(sheets.Skip(1).Select(s => $"'{s.Name}'!A1"),
            sheets["Crawl Summary"].Cells.Select(c => c.Hyperlink).OfType<ExcelHyperLink>().Select(h => h.ReferenceAddress));
        var chunks = sheets.Where(s => s.Name.StartsWith("Long Text", StringComparison.Ordinal))
            .SelectMany(s => s.Cells["F2:F4"]).Select(c => c.Text);
        Assert.Equal(run.Issues[0].Detail, string.Concat(chunks));
    }

    [Fact]
    public async Task Quick_still_validates_inputs_and_protects_existing_outputs()
    {
        await RunSnapshotStore.SaveAsync(ReportFixtures.Run(), _directory.FullName, default, false);
        var input = FilePath("snapshot.json");
        var output = FilePath("current.xlsx");
        var plan = FilePath("plan.json");
        File.WriteAllText(output, "previous");
        File.WriteAllText(plan, "invalid");
        foreach (var flag in new[] { "--keywords", "--neighborhoods", "--baseline", "--search-plan" })
            Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output, "--profile", "quick", flag, output]));
        Assert.Throws<InvalidDataException>(() => ReportCommand.Run(new(), [input, output, "--profile", "quick", "--search-plan", plan]));
        if (!OperatingSystem.IsWindows())
        {
            var alias = FilePath("baseline.json");
            File.CreateSymbolicLink(alias, output);
            Assert.Throws<ArgumentException>(() =>
                ReportCommand.Run(new(), [input, output, "--profile", "quick", "--baseline", alias]));
        }
        Assert.Equal("previous", File.ReadAllText(output));
    }

    [Fact]
    public async Task Dispatch_forwards_cancellation_to_all_report_producers()
    {
        var input = FilePath("snapshot.json");
        var output = FilePath("report.xlsx");
        File.WriteAllText(input, """{"host":"example.test"}""");
        File.WriteAllText(output, "previous");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Invalid live inputs ensure a missing token cannot start a crawl or contact GSC.
        Assert.Equal(130, await Program.DispatchAsync(["https://"], cancellation.Token));
        Assert.Equal(130, await Program.DispatchAsync(["crawl", "https://"], cancellation.Token));
        Assert.Equal(130, await Program.DispatchAsync(["gsc", "--csv"], cancellation.Token));
        Assert.Equal(130, await Program.DispatchAsync(["report", input, output], cancellation.Token));
        Assert.Equal("previous", File.ReadAllText(output));
        Assert.Equal(2, _directory.GetFileSystemInfos().Length);
    }

    [Fact]
    public async Task Replay_reads_legacy_snapshot_without_side_effects()
    {
        var input = FilePath("snapshot.json");
        var output = FilePath("replay.xlsx");
        File.WriteAllText(input, """
            {"host":"example.test","startUrl":"https://example.test/","crawledAt":"2025-01-01T00:00:00Z",
             "pages":[{"url":"https://example.test/Case","statusCode":200}]}
            """);
        var before = File.ReadAllBytes(input);

        Assert.Equal(0, await Program.Main(["report", input, output]));

        Assert.Equal(before, File.ReadAllBytes(input));
        Assert.True(File.Exists(output));
        Assert.Equal(2, _directory.GetFileSystemInfos().Length);
        using var workbook = new ExcelPackage(new FileInfo(output));
        Assert.Equal("https://example.test/Case", workbook.Workbook.Worksheets["Page Stats"].Cells[2, 1].Text);
    }

    [Fact]
    public void Render_failure_preserves_existing_report()
    {
        var output = FilePath("report.xlsx");
        ExcelReport.Write(new RunSnapshot(), output);
        var original = File.ReadAllBytes(output);
        var duplicate = new SnapshotPage { Url = "https://example.test/" };
        var invalid = new RunSnapshot { Pages = [duplicate, duplicate] };

        Assert.Throws<ArgumentException>(() => ExcelReport.Write(invalid, output));

        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.Single(_directory.GetFileSystemInfos());
    }

    [Fact]
    public void Invalid_json_preserves_existing_report()
    {
        var input = FilePath("snapshot.json");
        var output = FilePath("report.xlsx");
        File.WriteAllText(input, "{");
        File.WriteAllText(output, "original");
        var original = File.ReadAllBytes(output);

        Assert.Throws<JsonException>(() => ReportCommand.Run(new(), [input, output]));

        Assert.Equal(original, File.ReadAllBytes(output));
    }

    [Fact]
    public void Replay_rejects_missing_arguments_or_unsafe_destinations()
    {
        var input = FilePath("capture.xlsx");
        File.WriteAllText(input, "{}");

        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input]));
        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, FilePath("./capture.xlsx")]));
        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, FilePath("other.json")]));

        Assert.Equal("{}", File.ReadAllText(input));
        Assert.Single(_directory.GetFileSystemInfos());
    }

    [Fact]
    public void Replay_protects_snapshot_reached_through_a_symbolic_link()
    {
        if (OperatingSystem.IsWindows()) return; // Creating symlinks can require elevated privileges.

        var input = FilePath("snapshot.json");
        var output = FilePath("capture.xlsx");
        File.WriteAllText(output, "{}");
        File.CreateSymbolicLink(input, output);

        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output]));
        Assert.Equal("{}", File.ReadAllText(input));
    }

    [Fact]
    public void Replay_rejects_an_intermediate_link_in_the_snapshot_chain()
    {
        if (OperatingSystem.IsWindows()) return;

        var input = FilePath("snapshot.json");
        var output = FilePath("report.xlsx");
        var original = FilePath("original.json");
        File.WriteAllText(original, "{}");
        File.CreateSymbolicLink(output, "original.json");
        File.CreateSymbolicLink(input, "report.xlsx");
        var before = File.ReadAllBytes(input);

        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output]));

        Assert.Equal(before, File.ReadAllBytes(input));
        Assert.Equal(before, File.ReadAllBytes(original));
    }

    [Theory]
    [InlineData("captures/run/capture.xlsx")]
    [InlineData("child/../capture.xlsx")]
    public void Replay_rejects_an_alias_in_a_parent_of_the_destination_directory(string snapshotTarget)
    {
        if (OperatingSystem.IsWindows()) return;

        Directory.CreateDirectory(FilePath("captures/run/child"));
        Directory.CreateSymbolicLink(FilePath("child"), FilePath("captures/run/child"));
        Directory.CreateSymbolicLink(FilePath("alias"), FilePath("captures"));
        var input = FilePath("snapshot.json");
        var original = FilePath("captures/run/capture.xlsx");
        var output = FilePath("alias/run/capture.xlsx");
        File.WriteAllText(original, "{}");
        File.CreateSymbolicLink(input, snapshotTarget);
        var before = File.ReadAllBytes(input);

        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output]));

        Assert.Equal(before, File.ReadAllBytes(input));
        Assert.Equal(before, File.ReadAllBytes(original));
    }

    [Fact]
    public void Replay_rejects_an_output_link_to_the_selected_snapshot()
    {
        if (OperatingSystem.IsWindows()) return;

        var input = FilePath("snapshot.json");
        var output = FilePath("report.xlsx");
        File.WriteAllText(input, "{}");
        File.CreateSymbolicLink(output, input);
        var before = File.ReadAllBytes(input);

        Assert.Throws<ArgumentException>(() => ReportCommand.Run(new(), [input, output]));

        Assert.Equal(before, File.ReadAllBytes(input));
    }

    [Fact]
    public void Publication_replaces_both_reports_with_identical_bytes()
    {
        var first = FilePath("one.xlsx");
        var second = FilePath("two.xlsx");
        File.WriteAllText(first, "old");
        File.WriteAllText(second, "older");

        ExcelReport.WriteCopies(new RunSnapshot(), [first, second]);

        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
        Assert.Equal(2, _directory.GetFileSystemInfos().Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Second_publication_failure_restores_first_destination(bool existing)
    {
        var first = FilePath("one.xlsx");
        var second = FilePath("two.xlsx");
        if (existing) File.WriteAllText(first, "old");
        Directory.CreateDirectory(second);

        var error = Record.Exception(() => ExcelReport.WriteCopies(new RunSnapshot(), [first, second]));
        Assert.True(error is IOException or UnauthorizedAccessException);

        if (existing) Assert.Equal("old", File.ReadAllText(first));
        else Assert.False(File.Exists(first));
        Assert.True(Directory.Exists(second));
        Assert.Equal(existing ? 2 : 1, _directory.GetFileSystemInfos().Length);
    }
}
