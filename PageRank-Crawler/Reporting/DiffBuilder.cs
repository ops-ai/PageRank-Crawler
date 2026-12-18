using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public sealed class DiffResult
{
    public List<DiffPage> Added { get; set; } = [];

    public List<DiffPage> Removed { get; set; } = [];

    public List<DiffChange> Changed { get; set; } = [];

    public List<RankMove> Movers { get; set; } = [];

    public List<Issue> Opened { get; set; } = [];

    public List<Issue> Closed { get; set; } = [];
}

public sealed class DiffPage
{
    public string Url { get; set; } = "";

    public int StatusCode { get; set; }

    public string Title { get; set; } = "";

    public bool Indexable { get; set; }

    public double IndexablePageRank { get; set; }
}

public sealed class DiffChange
{
    public string Url { get; set; } = "";

    public string Field { get; set; } = "";

    public string Before { get; set; } = "";

    public string After { get; set; } = "";
}

public sealed class RankMove
{
    public string Url { get; set; } = "";

    public double Before { get; set; }

    public double After { get; set; }

    public double Delta { get; set; }
}

public static class DiffBuilder
{
    public static DiffResult Compare(RunSnapshot older, RunSnapshot newer)
    {
        var before = older.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var after = newer.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var result = new DiffResult();
        var oldRanks = new PageRankDisplay(older.Pages);
        var newRanks = new PageRankDisplay(newer.Pages);

        foreach (var page in newer.Pages.Where(page => !before.ContainsKey(page.Url)))
            result.Added.Add(ToPage(page));

        foreach (var page in older.Pages.Where(page => !after.ContainsKey(page.Url)))
            result.Removed.Add(ToPage(page));

        foreach (var page in newer.Pages)
        {
            if (!before.TryGetValue(page.Url, out var previous))
                continue;

            AddChange(result, page.Url, "status", previous.StatusCode.ToString(), page.StatusCode.ToString());
            AddChange(result, page.Url, "title", previous.Title, page.Title);
            AddChange(result, page.Url, "indexable", previous.IndexableReason, page.IndexableReason);

            if (older.EvidenceVersion != null && older.EvidenceVersion == newer.EvidenceVersion &&
                previous.Diagnostics is { Representation: not null } oldEvidence && page.Diagnostics is { } newEvidence &&
                oldEvidence.Representation == newEvidence.Representation)
            {
                foreach (var key in new[] { "bodyTokens", "titleTokens", "distinctOutgoingTargets", "outgoingOccurrences" })
                    if (oldEvidence.Measures.TryGetValue(key, out var a) && newEvidence.Measures.TryGetValue(key, out var b))
                        AddChange(result, page.Url, key, a.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            b.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            if (older.PhaseTwoVersion != null && older.PhaseTwoVersion == newer.PhaseTwoVersion)
            {
                var profile = previous
                    .Study.FirstOrDefault(r => r.Kind == "fingerprint")
                    ?.Values.GetValueOrDefault("comparison");
                if (
                    profile != null
                    && profile
                        == page.Study.FirstOrDefault(r => r.Kind == "fingerprint")
                            ?.Values.GetValueOrDefault("comparison")
                )
                {
                    var oldHistory = previous.Study.FirstOrDefault(r => r.Kind == "pageHistory");
                    var newHistory = page.Study.FirstOrDefault(r => r.Kind == "pageHistory");
                    foreach (var key in new[] { "bodyHash", "internalLinks", "externalLinks" })
                        if (
                            oldHistory?.Values.TryGetValue(key, out var a) == true
                            && newHistory?.Values.TryGetValue(key, out var b) == true
                        )
                            AddChange(result, page.Url, "phase2." + key, a, b);
                }
            }
            if (oldRanks.Indexable(previous) is not { } from || newRanks.Indexable(page) is not { } to)
                continue;
            var delta = to.Share - from.Share;
            if (Math.Abs(delta) > 0.000001)
            {
                result.Movers.Add(new RankMove
                {
                    Url = page.Url,
                    Before = from.Share,
                    After = to.Share,
                    Delta = delta
                });
            }
        }

        result.Movers = result.Movers.OrderByDescending(move => Math.Abs(move.Delta)).ToList();
        var oldIssues = older.Issues.Select(Key).ToHashSet(StringComparer.Ordinal);
        var newIssues = newer.Issues.Select(Key).ToHashSet(StringComparer.Ordinal);
        result.Opened = newer.Issues.Where(issue => !oldIssues.Contains(Key(issue))).ToList();
        result.Closed = older.Issues.Where(issue => !newIssues.Contains(Key(issue))).ToList();
        return result;
    }

    private static void AddChange(DiffResult result, string url, string field, string before, string after)
    {
        if (before == after)
            return;

        result.Changed.Add(new DiffChange { Url = url, Field = field, Before = before, After = after });
    }

    private static DiffPage ToPage(SnapshotPage page) => new()
    {
        Url = page.Url,
        StatusCode = page.StatusCode,
        Title = page.Title,
        Indexable = page.Indexable,
        IndexablePageRank = page.IndexablePageRank
    };

    private static string Key(Issue issue) => issue.Code + "\n" + issue.Url;
}
