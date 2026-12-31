using PageRank_Crawler.Models;

namespace PageRank_Crawler.Evidence;

internal static class PhaseTwoReport
{
    internal sealed record FieldRow(
        string SourceKey,
        string Metric,
        string Baseline,
        int Observations,
        string Availability,
        string Plan,
        string PriorEvidence
    );

    internal sealed record SampleRow(
        string Page,
        string Subject,
        string Metric,
        string Value,
        string Source
    );

    internal static IEnumerable<(string Page, EvidenceRecord Record)> Records(RunSnapshot run)
    {
        var evidence = Reporting.SnapshotEvidence.For(run);
        foreach (var record in run.Study)
            yield return (run.Host, record);
        foreach (var page in run.Pages)
        {
            foreach (var record in evidence.Study(page))
                yield return (page.Url, record);
            var document = evidence.Document(page);
            if (document?.Raw != null)
                foreach (var record in document.Raw.Study)
                    yield return (page.Url, record);
            if (document?.Rendered != null)
                foreach (var record in document.Rendered.Study)
                    yield return (page.Url, record);
        }
    }

    internal static IEnumerable<FieldRow> Fields(RunSnapshot run)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, r) in Records(run))
        foreach (var key in r.Values.Keys)
        {
            var id = r.Kind + "." + key;
            counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        foreach (var field in PhaseTwoCatalog.Rows)
        {
            var n = counts.GetValueOrDefault(field.Metric);
            yield return new(
                field.SourceKey,
                field.Metric,
                field.Baseline,
                n,
                n > 0 ? "observed" : Unavailable(field.Metric, run.PhaseTwoOptions),
                field.Plan,
                field.PreviousEvidence
            );
        }
    }

    private static string Unavailable(string metric, PhaseTwoOptions? options)
    {
        if (options != null)
        {
            var kind = metric.Split('.')[0];
            if (
                !options.Assets
                && (
                    kind.StartsWith("iptc", StringComparison.Ordinal)
                    || kind is "asset" or "exif" or "stream" or "preview" or "thumbnail" or "cue"
                    || metric
                        is "imageHistory.contentFirstSeen"
                            or "image.dHash"
                            or "image.coloredFraction"
                            or "image.dominantRgbBin"
                )
            )
                return "asset inspection disabled";
            if (
                !options.RuntimeText
                && metric is ("exception.message" or "console.message" or "dialog.message")
            )
                return "runtime message text disabled";
            if (!options.NodeStacks && metric == "node.creationScript")
                return "node creation stacks disabled";
            if (!options.Desktop && kind == "desktopViewport")
                return "desktop comparison disabled";
            if (
                !options.OwnerInventory
                && (
                    kind == "owner"
                    || metric is "location.verifiedLocationCount" or "location.siblingUrls"
                )
            )
                return "owner inventory unavailable";
        }
        return "no matching observation in this run";
    }

    internal static IEnumerable<SampleRow> Samples(RunSnapshot run)
    {
        var metrics = PhaseTwoCatalog.Rows.Select(r => r.Metric).ToHashSet(StringComparer.Ordinal);
        var shown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (page, r) in Records(run))
        foreach (var (key, value) in r.Values)
        {
            var id = r.Kind + "." + key;
            if (!metrics.Contains(id) || shown.GetValueOrDefault(id) >= 12)
                continue;
            shown[id] = shown.GetValueOrDefault(id) + 1;
            yield return new(page, r.Subject, id, value, r.Source);
        }
    }
}
