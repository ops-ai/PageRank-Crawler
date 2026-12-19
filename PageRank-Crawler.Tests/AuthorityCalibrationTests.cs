using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Commands;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class AuthorityCalibrationTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("authority-");
    private const string SITE = "https://example.test/";
    private static readonly DateOnly Start = new(2026, 6, 8);
    public void Dispose() => directory.Delete(true);

    private static RunSnapshot Snapshot() => new()
    {
        StartUrl = SITE,
        CrawledAt = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
        Pages = new List<string> { "A", "a", "b", "d" }.Select(path => new SnapshotPage
        {
            Url = SITE + path, StatusCode = 200, Title = path, Indexable = true
        }).ToList(),
        Links =
        [
            new() { From = SITE + "A", To = SITE + "a", Region = "nav" },
            new() { From = SITE + "a", To = SITE + "b", Region = "nav" },
            new() { From = SITE + "d", To = SITE + "b", Region = "nav" }
        ]
    };

    private static AuthorityObservation Row(string path, double position = 5) =>
        new(SITE + path, Start, Start.AddDays(6), "US", "mobile", "beans", "Similar demand, links and quality",
            Position: position, BaselineStart: new(2026, 5, 25), BaselineEnd: new(2026, 5, 31),
            BaselinePosition: 8, EditDate: new(2026, 6, 2), EditNote: "Updated copy");

    [Fact]
    public void Calibrates_same_cases_by_direction_with_ties_and_missing_metrics()
    {
        var run = Snapshot();
        var graph = AuthorityGraph.Build(run);
        var matches = AuthorityCalibration.Match(run, graph,
        [
            Row("A", 7) with { Impressions = 5, Indexed = false, VerifiedGooglebotVisits = 0 },
            Row("d", 7) with { Impressions = 5, Indexed = false },
            Row("a", 5) with { Impressions = 4, Indexed = false, VerifiedGooglebotVisits = 2 },
            Row("b", 2) with { Impressions = 1 },
            Row("B", 1)
        ]);
        var results = AuthorityCalibration.Compare(graph, matches).ToList();
        Assert.Equal(28, results.Count);
        AuthorityComparison Result(string metric) => results.Single(r => r.Model == "Equal" && r.Metric == metric);
        var change = Result("Position improvement");
        Assert.Equal(5, change.Submitted);
        Assert.Equal(4, change.Matched);
        Assert.Equal(1, change.ModelTies);
        Assert.Equal(1, change.MetricTies);
        Assert.Equal(1, change.Spearman);
        Assert.Equal(1, Result("GSC position (lower better)").Spearman);
        Assert.Equal(-1, Result("GSC impressions").Spearman);
        Assert.Equal("Constant outcome", Result("Indexed").Status);
        Assert.Equal("Metric unavailable", Result("Query relevance").Status);
        Assert.All(results.Where(r => r.Metric == "Verified Googlebot visits"), r =>
        {
            Assert.Equal(2, r.Missing);
            Assert.Equal(2, r.Sample);
            Assert.Equal(0.5, r.Coverage);
            Assert.Null(r.Spearman);
        });
        Assert.Contains(results, r => r.Model == "Main" && r.Status == "Constant model" && r.Spearman == null);
    }

    [Fact]
    public void Decimal_position_changes_preserve_constant_and_partial_ties()
    {
        var run = Snapshot();
        foreach (var link in run.Links) link.Region = "main";
        var graph = AuthorityGraph.Build(run);
        var matches = AuthorityCalibration.Match(run, graph,
        [
            Row("A", 2.2) with { BaselinePosition = 2.3 },
            Row("a", 1.1) with { BaselinePosition = 1.2 },
            Row("b", 4.3) with { BaselinePosition = 4.4 }
        ]);
        var changes = AuthorityCalibration.Compare(graph, matches).Where(r => r.Metric == "Position improvement").ToArray();
        Assert.Equal(4, changes.Length);
        Assert.All(changes, r =>
        {
            Assert.Equal(2, r.MetricTies);
            Assert.Equal("Constant outcome", r.Status);
            Assert.Null(r.Spearman);
        });
        var more = AuthorityCalibration.Match(run, graph, [Row("d", 7)]);
        var partial = AuthorityCalibration.Compare(graph, [.. matches, .. more]);
        Assert.All(partial.Where(r => r.Metric == "Position improvement"), r =>
        {
            Assert.Equal(2, r.MetricTies);
            Assert.NotNull(r.Spearman);
        });
    }

    [Fact]
    public void Http_finish_after_midnight_excludes_same_day_outcomes_and_edits()
    {
        var run = Snapshot();
        var graph = AuthorityGraph.Build(run);
        var request = new HttpObservation { StartedAt = new DateTimeOffset(2026, 6, 1, 23, 59, 59, TimeSpan.Zero) };
        run.Pages[0].Http = request;
        var june2 = new DateOnly(2026, 6, 2);
        var outcome = new AuthorityObservation(SITE + "A", june2, june2, "US", "all", "all", "matched", Impressions: 1);
        Assert.Equal(june2.AddDays(-1), AuthorityCalibration.Cutoff(run));
        request.ElapsedMs = 2500;
        Assert.Equal(june2, AuthorityCalibration.Cutoff(run));
        Assert.Throws<InvalidDataException>(() => AuthorityCalibration.Match(run, graph, [outcome]));
        Assert.Throws<InvalidDataException>(() => AuthorityCalibration.Match(run, graph, [Row("A")]));
        Assert.Single(AuthorityCalibration.Match(run, graph, [Row("A") with { EditDate = june2.AddDays(1) }]));
    }

    [Fact]
    public void Does_not_pool_queries_devices_markets_cohorts_periods_or_different_edits()
    {
        var run = Snapshot();
        var graph = AuthorityGraph.Build(run);
        var matches = AuthorityCalibration.Match(run, graph,
        [
            Row("A"), Row("d") with { Cohort = "Other" }, Row("a") with { Query = "tea" },
            Row("a") with { Device = "desktop" }, Row("a") with { Market = "UK" },
            Row("b") with { Start = Start.AddMonths(1), End = Start.AddMonths(1).AddDays(6) },
            Row("b") with { EditDate = new(2026, 6, 3) }
        ]);
        var changes = AuthorityCalibration.Compare(graph, matches).Where(r => r.Metric == "Position improvement").ToArray();
        Assert.Equal(7 * 4, changes.Length);
        Assert.All(changes, r => Assert.Equal(1, r.Sample));
    }

    [Fact]
    public void Rejects_foreign_duplicate_undated_leaky_and_incomplete_evidence()
    {
        var run = Snapshot();
        var graph = AuthorityGraph.Build(run);
        var row = Row("a");
        void Reject(params AuthorityObservation[] rows) =>
            Assert.Throws<InvalidDataException>(() => AuthorityCalibration.Match(run, graph, rows.ToList()));
        Reject(row with { Url = "https://other.test/a" });
        Reject(row with { Url = "https://example.test:8443/a" });
        Reject(row, row with { Cohort = "other" });
        Reject(row with { Start = new DateOnly(2026, 6, 1) });
        Reject(row with { BaselineStart = new DateOnly(2026, 5, 26) });
        Reject(row with { BaselineEnd = new DateOnly(2026, 6, 1) });
        Reject(row with { EditDate = new DateOnly(2026, 6, 1) });
        Reject(row with { EditDate = Start });
        Reject(row with { EditNote = null });
        Reject(row with { Impressions = 0 });
        Reject(row with { Position = double.PositiveInfinity });
        Reject(row with { Position = 1_000_000_000 });
        Reject(row with { BaselinePosition = double.MaxValue });
        Reject(row with { Impressions = long.MaxValue });
        Reject(row with { BaselinePosition = double.PositiveInfinity });
        Reject(row with { VerifiedGooglebotVisits = -1 });
        Reject(row with { Relevance = 1.1 });
        run.Pages[0].Http = new() { StartedAt = run.CrawledAt.AddDays(2) };
        Reject(row);
        run.CrawledAt = default;
        Reject(row);
    }

    [Fact]
    public void Preview_never_joins_observations()
    {
        var run = Snapshot();
        foreach (var p in run.Pages) p.XRobotsTag = "noindex";
        var graph = AuthorityGraph.Build(run);
        var matches = AuthorityCalibration.Match(run, graph, [Row("a")]);
        Assert.Null(Assert.Single(matches).Page);
        Assert.Empty(AuthorityCalibration.Compare(graph, matches));
    }

    [Fact]
    public async Task Offline_workbook_keeps_case_sensitive_matches_and_immutable_inputs()
    {
        var run = Snapshot();
        await RunSnapshotStore.SaveAsync(run, directory.FullName, default, updateLatest: false);
        var input = Path.Combine(directory.FullName, "snapshot.json");
        var before = File.ReadAllBytes(input);
        var output = Path.Combine(directory.FullName, "comparison.xlsx");
        var observations = Path.Combine(directory.FullName, "observations.json");
        const string json = """
            [
              {"url":"https://example.test/A","start":"2026-06-08","end":"2026-06-14",
               "market":"US","device":"mobile","query":"beans","cohort":"matched","impressions":0},
              {"url":"https://example.test/a","start":"2026-06-08","end":"2026-06-14",
               "market":"US","device":"mobile","query":"beans","cohort":"matched","position":2.2,
               "baselineStart":"2026-05-25","baselineEnd":"2026-05-31","baselinePosition":2.3,
               "editDate":"2026-06-02","editNote":"Added recipe","indexed":true,"relevance":0.8}
            ]
            """;
        File.WriteAllText(observations, json);
        string[] args = [input, output, "--observations", observations];
        Assert.Equal(0, await Program.DispatchAsync(["authority", .. args], default));
        Assert.Throws<IOException>(() => AuthorityCommand.Run(args, default));
        Assert.Equal(before, File.ReadAllBytes(input));
        Assert.Equal(json, File.ReadAllText(observations));
        using var package = new ExcelPackage(new FileInfo(output));
        var sheets = package.Workbook.Worksheets;
        Assert.Equal(7, sheets.Count);
        Assert.Contains("Authority v1", sheets["Method"].Cells[2, 1].Text);
        Assert.Equal(5, sheets["Authority"].Dimension.End.Row);
        Assert.Equal("Matched", sheets["Observations"].Cells[2, 2].Text);
        Assert.Equal("0", sheets["Observations"].Cells[2, 9].Text);
        Assert.Null(sheets["Observations"].Cells[3, 9].Value);
        Assert.Equal(0.1, sheets["Observations"].Cells[3, 20].Value);
        Assert.Contains("Insufficient", sheets["Calibration"].Cells[2, 21].Text);
        Assert.Equal(3, directory.GetFiles().Length);
    }

    [Fact]
    public async Task Bad_inputs_do_not_publish_or_replace_any_file()
    {
        await RunSnapshotStore.SaveAsync(Snapshot(), directory.FullName, default, updateLatest: false);
        var input = Path.Combine(directory.FullName, "snapshot.json");
        var output = Path.Combine(directory.FullName, "out.xlsx");
        var observations = Path.Combine(directory.FullName, "bad.json");
        string[] args = [input, output, "--observations", observations];
        Assert.Throws<ArgumentException>(() => AuthorityCommand.Run([input, input], default));
        Assert.Throws<OperationCanceledException>(() => AuthorityCommand.Run(args, new CancellationToken(true)));
        File.WriteAllText(observations, """[{"url":"https://example.test/a","unknown":123}]""");
        Assert.Throws<JsonException>(() => AuthorityCommand.Run(args, default));
        Assert.False(File.Exists(output));
        Assert.Equal(2, directory.GetFiles().Length);
    }
}
