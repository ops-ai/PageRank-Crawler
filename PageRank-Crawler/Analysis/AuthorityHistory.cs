using System.Security.Cryptography;
using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record AuthorityPair(string Id, string Snapshot, string Observations, string? Environment = null);

internal sealed class AuthorityHistory
{
    private sealed record Window(string Site, string Environment, DateOnly Start, DateOnly End,
        string Market, string Device, string Query, string Cohort);

    private sealed record Series(string Site, string Environment, string Market, string Device,
        string Query, string Cohort, int WindowDays, string Metric, string Model);

    private sealed record Point(string PairId, string Start, string End, string? BaselineStart,
        string? BaselineEnd, string? EditDate, int Submitted, int Matched, int Missing, int Sample,
        string SampleUrlsSha256, int Population, double Coverage, int ModelTies, int MetricTies,
        double? Spearman, string Status);

    private sealed record Period(DateOnly Start, DateOnly End, string Market, string Device, string Query,
        string Cohort, int Submitted, int Matched);

    private sealed record Entry(string Id, string Environment, string Site, DateTimeOffset CrawledAt,
        DateOnly Cutoff, string Snapshot, string SnapshotSha256, string Observations, string ObservationsSha256,
        string Status, List<Period> Windows);

    private readonly List<Entry> pairs = [];
    private readonly Dictionary<Series, List<Point>> series = [];
    private readonly HashSet<Window> windows = [];
    private readonly HashSet<(Window Scope, string Url)> observations = [];
    private readonly Dictionary<(string Site, string Environment, DateTimeOffset Crawl), string> snapshots = [];

    internal void Append(AuthorityPair pair, string environment, RunSnapshot snapshot, string snapshotSha256,
        List<AuthorityObservation> rows, string observationsSha256, DateOnly today, CancellationToken token)
    {
        if (rows.Count == 0) throw new InvalidDataException($"No observations in {pair.Id}.");
        var graph = AuthorityGraph.Build(snapshot, token);
        var matches = AuthorityCalibration.Match(snapshot, graph, rows);
        var site = graph.Site.GetLeftPart(UriPartial.Authority);
        var crawl = (site, environment, snapshot.CrawledAt);
        if (snapshots.TryGetValue(crawl, out var previous) && previous != snapshotSha256)
            throw new InvalidDataException($"Different snapshots for the same crawl in {pair.Id}.");
        snapshots[crawl] = snapshotSha256;

        var periods = new List<Period>();
        foreach (var group in matches.GroupBy(m => new Window(site, environment, m.Row.Start,
            m.Row.End, m.Row.Market, m.Row.Device, m.Row.Query, m.Row.Cohort)))
        {
            token.ThrowIfCancellationRequested();
            var key = group.Key;
            if (key.End >= today) throw new InvalidDataException($"Use completed UTC days in {pair.Id}.");
            if (!windows.Add(key)) throw new InvalidDataException($"Repeated calibration window in {pair.Id}.");
            // Enforce the standalone one-cohort-per-URL rule across files as well.
            var scope = key with { Cohort = "" };
            if (group.Any(m => !observations.Add((scope, m.Row.Url))))
                throw new InvalidDataException($"Repeated observation across cohorts in {pair.Id}.");
            periods.Add(new(key.Start, key.End, key.Market, key.Device, key.Query, key.Cohort,
                group.Count(), group.Count(m => m.Page != null)));
        }

        var status = graph.Preview ? "Preview excluded" : graph.Pages.Count == 0 ? "No eligible pages" : "Compared";
        pairs.Add(new(pair.Id, environment, site, snapshot.CrawledAt, AuthorityCalibration.Cutoff(snapshot),
            pair.Snapshot, snapshotSha256, pair.Observations, observationsSha256, status, periods));

        foreach (var (row, sample) in AuthorityCalibration.CompareSamples(graph, matches))
        {
            token.ThrowIfCancellationRequested();
            var days = DateOnly.ParseExact(row.End, "O").DayNumber - DateOnly.ParseExact(row.Start, "O").DayNumber + 1;
            var key = new Series(site, environment, row.Market, row.Device, row.Query,
                row.Cohort, days, row.Metric, row.Model);
            if (!series.TryGetValue(key, out var points)) series[key] = points = [];
            var urls = sample.Select(m => m.Row.Url).Order(StringComparer.Ordinal);
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(urls)));
            points.Add(new(pair.Id, row.Start, row.End, row.BaselineStart, row.BaselineEnd, row.EditDate,
                row.Submitted, row.Matched, row.Missing, row.Sample, fingerprint, row.Population,
                row.Coverage, row.ModelTies, row.MetricTies, row.Spearman, row.Status));
        }
    }

    internal byte[] Serialize(JsonSerializerOptions options) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        Version = 1,
        ModelVersion = "Authority v1",
        Interpretation = "Descriptive only. Check samples, ties, timing and confounders. No causal lift or winning model.",
        Pairs = pairs,
        Trends = series.Select(item => new
        {
            item.Key.Site, item.Key.Environment, item.Key.Market, item.Key.Device, item.Key.Query,
            item.Key.Cohort, item.Key.WindowDays, item.Key.Metric, item.Key.Model,
            Points = item.Value.OrderBy(p => p.Start, StringComparer.Ordinal)
                .ThenBy(p => p.BaselineStart, StringComparer.Ordinal).ThenBy(p => p.EditDate, StringComparer.Ordinal)
        })
    }, options);
}
