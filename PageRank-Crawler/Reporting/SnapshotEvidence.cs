using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed class SnapshotEvidence
{
    private readonly string? _directory;
    private string? _url;
    private SnapshotPage? _loaded;

    private SnapshotEvidence(string? directory) => _directory = directory;

    internal static SnapshotEvidence For(RunSnapshot run) => new(run.EvidenceDirectory);

    internal static SnapshotEvidence For(string? directory) => new(directory);

    internal DocumentCapture? Document(SnapshotPage page)
    {
        if (page.Document != null)
            return page.Document;

        return Load(page)?.Document;
    }

    internal IReadOnlyList<EvidenceRecord> Study(SnapshotPage page)
    {
        if (page.Study.Count > 0)
            return page.Study;

        return Load(page)?.Study ?? [];
    }

    private SnapshotPage? Load(SnapshotPage page)
    {
        if (string.IsNullOrWhiteSpace(_directory))
            return null;

        if (_url == page.Url)
            return _loaded;

        _url = page.Url;
        _loaded = RunSnapshotStore.LoadPageEvidence(_directory, page.Url);
        return _loaded;
    }
}
