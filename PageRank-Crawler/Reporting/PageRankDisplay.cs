using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record PageRankMetrics(int Rank, double Score, double Share, double Original, string Source);

internal sealed class PageRankDisplay
{
    private readonly Dictionary<SnapshotPage, PageRankMetrics> _raw;
    private readonly Dictionary<SnapshotPage, PageRankMetrics> _indexable;

    internal IReadOnlyList<SnapshotPage> OrderedPages { get; }

    internal PageRankDisplay(IEnumerable<SnapshotPage> pages)
    {
        OrderedPages = pages.Where(p => !p.GscOnly)
            .OrderByDescending(RawValue).ThenBy(p => p.Url, StringComparer.Ordinal).ToArray();
        _raw = Measure(OrderedPages, RawValue, p => p.PageRankSource);
        _indexable = Measure(OrderedPages.OrderByDescending(IndexableValue), IndexableValue, p => p.IndexablePageRankSource);
    }

    // Both graphs have a positive base score. Zero is the snapshot default for an absent score.
    internal static double? RawValue(SnapshotPage? page) =>
        page is { GscOnly: false, PageRank: > 0 } && double.IsFinite(page.PageRank) ? page.PageRank : null;

    internal static double? IndexableValue(SnapshotPage? page) =>
        page?.HasIndexablePageRank == true ? page.IndexablePageRank : null;

    internal PageRankMetrics? Raw(SnapshotPage? page) => page == null ? null : _raw.GetValueOrDefault(page);
    internal PageRankMetrics? Indexable(SnapshotPage? page) => page == null ? null : _indexable.GetValueOrDefault(page);

    private static Dictionary<SnapshotPage, PageRankMetrics> Measure(IEnumerable<SnapshotPage> descending,
        Func<SnapshotPage, double?> original, Func<SnapshotPage, string?> source)
    {
        var ranked = descending.Select(page => (Page: page, Value: original(page).GetValueOrDefault()))
            .TakeWhile(item => item.Value > 0).ToArray();
        if (ranked.Length == 0) return [];

        // Divide first so the total cannot overflow even for large finite engine values.
        var max = ranked[0].Value;
        var scaledTotal = ranked.Sum(item => item.Value / max);
        var result = new Dictionary<SnapshotPage, PageRankMetrics>(ranked.Length);
        var rank = 0;
        for (int i = 0; i < ranked.Length; i++)
        {
            var (page, value) = ranked[i];
            if (i == 0 || value != ranked[i - 1].Value) rank = i + 1;
            var relative = value / max;
            var engine = source(page);
            result[page] = new(rank, 100 * relative, relative / scaledTotal, value,
                string.IsNullOrWhiteSpace(engine) ? "Unknown (not recorded)" : engine);
        }
        return result;
    }
}
