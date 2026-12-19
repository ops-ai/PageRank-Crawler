using Microsoft.Extensions.Logging.Abstractions;
using OfficeOpenXml;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class ReportPublisherTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("publication-");
    private readonly string _host = $"{Guid.NewGuid():N}.test";
    private string Current => Path.GetFullPath($"{_host}.xlsx");
    private string Folder(string stamp) => Path.Combine(_root.FullName, _host, stamp);
    private string Archive(string stamp) => Path.Combine(Folder(stamp), $"{_host}.xlsx");
    private string Capture(string stamp) => Path.Combine(Folder(stamp), "snapshot.json");
    private const string First = "20260102-120000";
    private const string Next = "20260103-120000";
    private AppConfig Config => new() { Crawl = new() { RunsDirectory = _root.FullName }, Neo4j = new() { Uri = "invalid" } };

    public void Dispose()
    {
        File.Delete(Current);
        _root.Delete(true);
    }

    private RunSnapshot Run(int offset = 0)
    {
        var run = ReportFixtures.Login();
        run.Host = _host;
        run.StartUrl = $"https://{_host}/";
        run.CrawledAt = run.CrawledAt.AddDays(offset);
        foreach (var page in run.Pages) page.Url = page.Url.Replace(ReportFixtures.Site + "/", run.StartUrl);
        foreach (var issue in run.Issues) issue.Url = issue.Url.Replace(ReportFixtures.Site + "/", run.StartUrl);
        return run;
    }

    private Task Save(RunSnapshot run, string stamp, string? inventory = null) =>
        ReportPublisher.SaveAndPublishAsync(run, _root.FullName, Folder(stamp),
            new(LocationMode.Neighborhoods, inventory), NullLogger.Instance, default);

    private static (string Id, string Reach, string Status) Read(string path)
    {
        using var file = new ExcelPackage(new FileInfo(path));
        var review = file.Workbook.Worksheets["Needs Review"];
        return (review.Cells["F5"].Text, review.Cells["C5"].Text,
            file.Workbook.Worksheets["Finding History"].Cells["B2"].Text);
    }

    [Fact]
    public async Task Quick_profile_preserves_crawl_and_csv_evidence_for_a_full_replay()
    {
        var config = Config;
        config.Crawl.AnalysisProfile = "quick";
        var run = Run();
        run.Keywords = ["Login"];
        run.Links.Add(new() { From = run.Pages[0].Url, To = run.Pages[1].Url, Region = "main", AnchorText = "Login" });
        run.Pages[0].PageRank = 0.25;
        var version = ReportPublisher.Version(run);
        var options = ReportOptions.Parse(config.Crawl, []);
        await ReportPublisher.SaveAndPublishAsync(run, _root.FullName, Folder(First), options, NullLogger.Instance, default);
        Assert.Equal(version, ReportPublisher.Version(RunSnapshotStore.Load(Capture(First))));
        Assert.Equal(File.ReadAllBytes(Current), File.ReadAllBytes(Archive(First)));
        using (var book = new ExcelPackage(new FileInfo(Current)))
        {
            var sheets = book.Workbook.Worksheets;
            Assert.Equal(new[] { "Crawl Summary", "Page Stats", "Issue Detail" }, sheets.Select(s => s.Name));
            Assert.Equal(run.Issues.Count + 1, sheets["Issue Detail"].Dimension.End.Row);
            Assert.Contains(sheets["Crawl Summary"].Cells, c => c.Text.Contains("Skipped finding review"));
        }

        File.WriteAllText(Path.Combine(_root.FullName, "Pages.csv"),
            $"Top pages,Clicks,Impressions,CTR,Position\n{run.Pages[0].Url},17,100,17%,3\n");
        config.Crawl.AnalysisProfile = "full";
        await GscCommand.RunAsync(config, NullLogger.Instance, ["--csv", _root.FullName, "--profile", "quick"], default);
        Assert.Equal(File.ReadAllBytes(Current), File.ReadAllBytes(Archive(First)));
        using (var book = new ExcelPackage(new FileInfo(Current)))
        {
            var sheets = book.Workbook.Worksheets;
            Assert.Null(sheets["Finding History"]);
            var pages = sheets["Page Stats"];
            var clicks = pages.Cells.Single(c => c.Text == "Clicks").Start.Column;
            Assert.Equal("17", pages.Cells[2, clicks].Text);
            Assert.Empty(pages.Cells[3, clicks].Text);
        }

        var refreshed = RunSnapshotStore.Load(Capture(First));
        Assert.True(refreshed.GscImported);
        Assert.Equal("Login", Assert.Single(refreshed.Links).AnchorText);
        Assert.Equal("Login", Assert.Single(refreshed.Keywords));
        var saved = File.ReadAllBytes(Capture(First));
        var replay = Path.Combine(_root.FullName, "replay.xlsx");
        config.Crawl.AnalysisProfile = "quick";
        ReportCommand.Run(config, [Capture(First), replay, "--profile", "FULL", "--locations", "off"]);
        Assert.Equal(saved, File.ReadAllBytes(Capture(First)));
        using var full = new ExcelPackage(new FileInfo(replay));
        foreach (var name in new[] { "Link Detail", "GSC Pages", "Topic Clusters", "Link Opportunities", "Authority Simulation" })
            Assert.NotNull(full.Workbook.Worksheets[name]);
    }

    [Fact]
    public async Task Crawl_and_Gsc_refresh_publish_matching_copies()
    {
        await Save(Run(), First);
        var first = Current;
        var second = Archive(First);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
        var before = Read(first);
        Assert.NotEmpty(before.Id);
        Assert.Contains("Search traffic unknown", before.Reach);
        var stale = Path.Combine(_root.FullName, "pre-import.json");
        File.Copy(Capture(First), stale);

        foreach (var (clicks, mode) in new[] { (17, "cities"), (31, "off") })
        {
            File.WriteAllText(Path.Combine(_root.FullName, "Pages.csv"),
                $"Top pages,Clicks,Impressions,CTR,Position\nhttps://{_host}/login,{clicks},100,17%,3\n");
            await GscCommand.RunAsync(Config, NullLogger.Instance, ["--csv", _root.FullName, "--locations", mode], default);
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
            using (var book = new ExcelPackage(new FileInfo(first)))
                Assert.Equal(mode == "cities", book.Workbook.Worksheets.Any(s => s.Name == "Cities"));
            var after = Read(second);
            Assert.Equal(before.Id, after.Id);
            Assert.Contains($"{clicks} clicks", after.Reach);
            Assert.Equal("Baseline", after.Status);
            Assert.Equal(Capture(First), Assert.Single(RunSnapshotStore.List(_root.FullName, _host)));
            Assert.True(RunSnapshotStore.Load(Capture(First)).GscImported);
            var saved = File.ReadAllBytes(first);
            Assert.Throws<InvalidOperationException>(() => ReportCommand.Run(Config, [stale, first]));
            Assert.Equal(saved, File.ReadAllBytes(first));
            File.Copy(Capture(First), stale, true);
        }
    }

    [Fact]
    public async Task Keyword_override_checks_the_saved_revision_for_both_managed_outputs()
    {
        var run = Run();
        run.Keywords = ["saved"];
        await Save(run, First);
        var input = Capture(First);
        var original = File.ReadAllBytes(input);
        var file = Path.Combine(_root.FullName, "keywords.txt");
        File.WriteAllText(file, "override");
        var stale = RunSnapshotStore.Load(input);
        stale.Keywords = ["older"];
        var dir = Path.Combine(_root.FullName, "stale");
        await RunSnapshotStore.SaveAsync(stale, dir, default, false);
        foreach (var output in new[] { Current, Archive(First) })
        {
            ReportCommand.Run(Config, [input, output, "--keywords", file]);
            Assert.Equal(original, File.ReadAllBytes(input));
            var published = File.ReadAllBytes(output);
            File.WriteAllText(file, "saved");
            Assert.Throws<InvalidOperationException>(() => ReportCommand.Run(Config,
                [Path.Combine(dir, "snapshot.json"), output, "--keywords", file]));
            Assert.Equal(published, File.ReadAllBytes(output));
            File.WriteAllText(file, "override");
        }
    }

    [Fact]
    public async Task Older_completion_preserves_latest_snapshot_and_reports_and_allows_separate_replay()
    {
        await Save(Run(1), Next);
        var report = File.ReadAllBytes(Current);
        var latest = Path.Combine(_root.FullName, _host, "latest.json");
        var capture = File.ReadAllBytes(latest);
        await Save(Run(), First);
        Assert.True(File.Exists(Archive(First)));
        Assert.Equal(capture, File.ReadAllBytes(latest));
        Assert.Equal(capture, File.ReadAllBytes(Capture(Next)));
        Assert.Throws<InvalidOperationException>(() => ReportCommand.Run(Config, [Capture(First), Current]));
        Assert.Equal(report, File.ReadAllBytes(Current));
        Assert.Equal(report, File.ReadAllBytes(Archive(Next)));

        var output = Path.Combine(_root.FullName, "review.xlsx");
        var inventory = Path.Combine(_root.FullName, "areas.json");
        File.WriteAllText(inventory, """{"version":1}""");
        ReportCommand.Run(new(), [Capture(Next), output, "--neighborhoods", inventory]);
        Assert.Equal("Persistent", Read(output).Status);
        Assert.Equal(capture, File.ReadAllBytes(Capture(Next)));
    }

    [Fact]
    public async Task Locked_current_keeps_both_previous_reports_then_retry_succeeds()
    {
        await Save(Run(), First);
        var original = File.ReadAllBytes(Current);
        var run = Run();
        run.Pages[0].HasSearchPerformanceRow = true;
        run.Pages[0].Clicks = 50;
        await RunSnapshotStore.SaveAsync(run, Folder(First), default);
        Directory.CreateDirectory(Folder("20260101-120000")); // Reporting adds an in-memory history gap.
        void Publish() => ReportPublisher.Publish(run, _root.FullName, new(), [Current, Archive(First)], default);
        using (File.Open(Current, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(Publish);
        Assert.Equal(original, File.ReadAllBytes(Current));
        Assert.Equal(original, File.ReadAllBytes(Archive(First)));
        Publish();
        Assert.Contains("50 clicks", Read(Current).Reach);
        Assert.Equal(File.ReadAllBytes(Current), File.ReadAllBytes(Archive(First)));
        Assert.Equal(2, Directory.GetFiles(Folder(First)).Length);
    }

    [Fact]
    public async Task Concurrent_refreshes_from_same_revision_cannot_overwrite_each_other()
    {
        await Save(Run(), First);
        var original = ReportPublisher.Version(RunSnapshotStore.Load(Capture(First)));
        async Task<bool> Refresh(int clicks)
        {
            var run = Run();
            run.Pages[0].HasSearchPerformanceRow = true;
            run.Pages[0].Clicks = clicks;
            try
            {
                await ReportPublisher.SaveAndPublishAsync(run, _root.FullName, Folder(First), new(LocationMode.Off),
                    NullLogger.Instance, default, original);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }

        var results = await Task.WhenAll(Refresh(20), Refresh(40));
        Assert.Single(results, published => published);
        var clicks = results[0] ? 20 : 40;
        Assert.Equal(clicks, RunSnapshotStore.Load(Capture(First)).Pages[0].Clicks);
        Assert.Equal(File.ReadAllBytes(Capture(First)), File.ReadAllBytes(Path.Combine(_root.FullName, _host, "latest.json")));
        Assert.Contains($"{clicks} clicks", Read(Current).Reach);
        Assert.Equal(File.ReadAllBytes(Current), File.ReadAllBytes(Archive(First)));
    }

    [Fact]
    public void Cancellation_after_first_replacement_rolls_back_the_pair()
    {
        var first = Path.Combine(_root.FullName, "a.xlsx");
        var second = Path.Combine(_root.FullName, "b.xlsx");
        File.WriteAllText(first, "old");
        File.WriteAllText(second, "old");
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            ExcelReport.WriteCopies(Run(), [first, second], cancellationToken: cancel.Token,
                beforeCommit: () =>
                {
                    Assert.NotEqual("old", File.ReadAllText(first));
                    cancel.Cancel();
                }));
        Assert.Equal("old", File.ReadAllText(first));
        Assert.Equal("old", File.ReadAllText(second));
        Assert.Equal(2, _root.GetFiles().Length);
    }

    [Fact]
    public async Task Misconfigured_neighborhood_path_survives_and_saved_capture_can_be_replayed()
    {
        const string data = """{"version":1}""";
        File.WriteAllText(Current, data);
        await Assert.ThrowsAsync<ArgumentException>(() => Save(Run(), First, Current));
        Assert.Equal(data, File.ReadAllText(Current));
        Assert.True(File.Exists(Capture(First)));
        Assert.False(File.Exists(Archive(First)));
    }
}
