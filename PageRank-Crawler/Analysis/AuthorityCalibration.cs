using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record AuthorityObservation(
    string Url, DateOnly Start, DateOnly End, string Market, string Device, string Query, string Cohort,
    long? Impressions = null, double? Position = null, long? VerifiedGooglebotVisits = null,
    bool? Indexed = null, bool? CanonicalAgreement = null, double? Relevance = null,
    DateOnly? BaselineStart = null, DateOnly? BaselineEnd = null, double? BaselinePosition = null,
    DateOnly? EditDate = null, string? EditNote = null)
{
    // Convert the validated positions before subtraction so identical decimal changes stay tied.
    internal double? Improvement => BaselinePosition is { } before && Position is { } after
        ? (double)decimal.Round((decimal)before - (decimal)after, 6, MidpointRounding.AwayFromZero)
        : null;
}

internal sealed record AuthorityMatch(AuthorityObservation Row, PageAuthority? Page, string Status);

internal sealed record AuthorityComparison(string Market, string Device, string Query, string Cohort,
    string Start, string End, string? BaselineStart, string? BaselineEnd, string? EditDate,
    string Metric, string Model, int Submitted, int Matched, int Missing, int Sample, int Population,
    double Coverage, int ModelTies, int MetricTies, double? Spearman, string Status);

internal static class AuthorityCalibration
{
    // Ranking converts counts to double. Reject lossy integer conversions that could create false ties.
    private const long MAX_EXACT_COUNT = (1L << 53) - 1;
    private const string POSITION_IMPROVEMENT = "Position improvement";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static List<AuthorityObservation> Load(string path)
    {
        using var file = File.OpenRead(path);
        return Load(file);
    }

    internal static List<AuthorityObservation> Load(Stream file)
    {
        return JsonSerializer.Deserialize<List<AuthorityObservation>>(file, Options)
            ?? throw new InvalidDataException("Supply a JSON array of observations.");
    }

    // Neither crawl start nor the last HTTP observation establishes browser completion.
    internal static DateOnly Cutoff(RunSnapshot run) => DateOnly.FromDateTime(run.Pages
        .Select(p => RequestEnd(p.Http)).Append(run.CrawledAt.UtcDateTime).Max());

    private static DateTime RequestEnd(HttpObservation? http)
    {
        if (http == null || http.StartedAt == default) return default;
        var start = http.StartedAt.UtcDateTime;
        if (http.ElapsedMs is not { } ms) return start;
        if (!double.IsFinite(ms) || ms < 0 || ms > (DateTime.MaxValue - start).TotalMilliseconds)
            throw new InvalidDataException("Invalid HTTP elapsed time in the saved crawl.");
        return start.AddMilliseconds(ms);
    }

    // Leave six decimal places within 15 significant digits for the reported change.
    private static bool ValidPosition(double position) =>
        double.IsFinite(position) && position is >= 1 and < 1_000_000_000;

    internal static List<AuthorityMatch> Match(RunSnapshot run, AuthorityGraph graph, List<AuthorityObservation> rows)
    {
        if (rows.Count > 0 && run.CrawledAt == default)
            throw new InvalidDataException("A dated snapshot is required for calibration.");

        var first = DateOnly.FromDateTime(run.CrawledAt.UtcDateTime);
        var cutoff = Cutoff(run);
        var pages = graph.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var keys = new HashSet<(string, DateOnly, DateOnly, string, string, string)>();
        var matches = new List<AuthorityMatch>();
        foreach (var row in rows)
        {
            var number = matches.Count + 1;
            InvalidDataException Invalid(string issue) => new($"Observation {number} requires {issue}.");
            if (row == null || !AuthorityGraph.SameOrigin(graph.Site, row.Url))
                throw Invalid("a URL on the snapshot origin");
            if (new[] { row.Market, row.Device, row.Query, row.Cohort }.Any(string.IsNullOrWhiteSpace))
                throw Invalid("market, device, query and matched cohort");
            if (row.Start <= cutoff || row.End < row.Start)
                throw Invalid("an ordered window strictly after the crawl (UTC)");
            if (!keys.Add((row.Url, row.Start, row.End, row.Market, row.Device, row.Query)))
                throw Invalid("one cohort and one record per URL, period, market, device and query");
            if (row.Impressions is < 0 or > MAX_EXACT_COUNT || row.VerifiedGooglebotVisits is < 0 or > MAX_EXACT_COUNT
                || row.Position is { } position && (!ValidPosition(position) || row.Impressions == 0)
                || row.Relevance is { } relevance && (!double.IsFinite(relevance) || relevance is < 0 or > 1 || row.Query == "all"))
                throw Invalid("valid counts, position with nonzero or unknown impressions, and query-specific relevance in [0,1]");

            var edited = row.EditDate != null || row.BaselinePosition != null || row.BaselineStart != null
                || row.BaselineEnd != null || row.EditNote != null;
            if (edited && (row.BaselineStart is not { } start || start == default || row.BaselineEnd is not { } end
                || end >= first || end.DayNumber - start.DayNumber != row.End.DayNumber - row.Start.DayNumber
                || row.EditDate is not { } edit || edit <= cutoff || edit >= row.Start
                || row.BaselinePosition is not { } prior || !ValidPosition(prior)
                || row.Position == null || string.IsNullOrWhiteSpace(row.EditNote)))
                throw Invalid("pre-crawl baseline dates of equal duration, both positions and a documented edit between crawl and outcome");

            var page = graph.Preview ? null : pages.GetValueOrDefault(row.Url);
            matches.Add(new(row, page, graph.Preview ? "Preview excluded" : page == null ? "No eligible URL" : "Matched"));
        }
        return matches;
    }

    private static double? Indicator(bool? value) => value switch { true => 1, false => 0, null => null };

    private static readonly (string Name, Func<AuthorityObservation, double?> Value)[] Metrics =
    [
        ("GSC impressions", r => r.Impressions),
        ("GSC position (lower better)", r => -r.Position),
        ("Verified Googlebot visits", r => r.VerifiedGooglebotVisits),
        ("Indexed", r => Indicator(r.Indexed)),
        ("Canonical agreement", r => Indicator(r.CanonicalAgreement)),
        ("Query relevance", r => r.Relevance),
        (POSITION_IMPROVEMENT, r => r.Improvement)
    ];

    private static readonly (string Name, Func<PageAuthority, double> Rank)[] Models =
    [
        ("Equal", p => p.Equal.Rank),
        ("Placement", p => p.Placement.Rank),
        ("Discounted", p => p.Discounted.Rank),
        ("Main", p => p.Main.Rank)
    ];

    internal static IEnumerable<AuthorityComparison> Compare(AuthorityGraph graph, List<AuthorityMatch> matches) =>
        CompareSamples(graph, matches).Select(result => result.Comparison);

    internal static IEnumerable<(AuthorityComparison Comparison, AuthorityMatch[] Sample)> CompareSamples(
        AuthorityGraph graph, List<AuthorityMatch> matches)
    {
        if (graph.Preview || graph.Pages.Count == 0) yield break;

        foreach (var (metric, value) in Metrics)
        {
            var change = metric == POSITION_IMPROVEMENT;
            var groups = matches.GroupBy(m => new
            {
                m.Row.Market, m.Row.Device, m.Row.Query, m.Row.Cohort, m.Row.Start, m.Row.End,
                BaselineStart = change ? m.Row.BaselineStart : null,
                BaselineEnd = change ? m.Row.BaselineEnd : null,
                EditDate = change ? m.Row.EditDate : null
            });
            foreach (var group in groups)
            {
                var key = group.Key;
                var matched = group.Where(m => m.Page != null).ToArray();
                var sample = matched.Where(m => value(m.Row) != null).ToArray();
                var outcome = AuthorityGraph.MidRanks(sample.Select(m => value(m.Row)!.Value).ToArray());
                foreach (var (model, rank) in Models)
                {
                    // Rerank the exact same complete cases per metric, with larger always better.
                    var modelRanks = AuthorityGraph.MidRanks(sample.Select(m => -rank(m.Page!)).ToArray());
                    var modelTies = sample.Length - modelRanks.Distinct().Count();
                    var metricTies = sample.Length - outcome.Distinct().Count();
                    var status = sample.Length switch
                    {
                        0 when change && key.EditDate == null => "No documented change",
                        0 when matched.Length == 0 => "No eligible matches",
                        0 => "Metric unavailable",
                        < 3 => "Insufficient (need 3)",
                        _ when modelTies == sample.Length - 1 => "Constant model",
                        _ when metricTies == sample.Length - 1 => "Constant outcome",
                        _ => "Descriptive only"
                    };
                    yield return (new(key.Market, key.Device, key.Query, key.Cohort, key.Start.ToString("O"),
                        key.End.ToString("O"), key.BaselineStart?.ToString("O"), key.BaselineEnd?.ToString("O"),
                        key.EditDate?.ToString("O"), metric, model, group.Count(), matched.Length,
                        matched.Length - sample.Length, sample.Length, graph.Pages.Count,
                        (double)sample.Length / graph.Pages.Count, modelTies, metricTies,
                        status == "Descriptive only" ? Correlation(modelRanks, outcome) : null, status), sample);
                }
            }
        }
    }

    private static double Correlation(double[] x, double[] y)
    {
        var center = (x.Length + 1d) / 2;
        double xy = 0, xx = 0, yy = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var dx = x[i] - center;
            var dy = y[i] - center;
            xy += dx * dy;
            xx += dx * dx;
            yy += dy * dy;
        }
        return xy / Math.Sqrt(xx * yy);
    }
}
