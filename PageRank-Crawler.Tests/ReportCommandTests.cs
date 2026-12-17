using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class ReportCommandTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pagerank-replay-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string FilePath(string name) => Path.Combine(_directory.FullName, name);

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
