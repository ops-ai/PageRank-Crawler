using System.Security.Cryptography;
using System.Text.Json;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Benchmark;

internal sealed record SnapshotId(string StartUrl, DateTimeOffset CrawledAt, string Sha256,
    int LocalPages, int LocalLinks, int IncompleteSources, CrawlLimits? Limits);

internal sealed record BenchmarkSnapshot(SnapshotId Id, string Domain, RunSnapshot Run,
    HashSet<string> Incomplete, HashSet<string> UnverifiedLimit)
{
    // Read only snapshot features. In particular an old crawl can carry a later
    // GSC import. Neither impressions nor stored authority estimates may enter scoring.
    private sealed record Capture(string Host, string StartUrl, JsonElement CrawledAt,
        List<SnapshotPage> Pages, List<SnapshotLink> Links, List<KeywordHit>? KeywordHits,
        List<NearDuplicate>? Duplicates, CrawlLimits? Limits);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false
    };

    internal static BenchmarkSnapshot Load(string path)
    {
        using var file = File.OpenRead(path);
        using var sha = SHA256.Create();
        using var input = new CryptoStream(file, sha, CryptoStreamMode.Read);
        var source = JsonSerializer.Deserialize<Capture>(input, Options);
        if (source?.Pages is not { Count: > 0 } || source.Links == null ||
            !Uri.TryCreate(source.StartUrl, UriKind.Absolute, out var start) ||
            start.Scheme is not ("http" or "https") || start.UserInfo != "" ||
            !string.Equals(start.Host, source.Host, StringComparison.OrdinalIgnoreCase) ||
            DomainNames.Registrable(start.IdnHost) is not { } domain)
            throw new InvalidDataException("Expected a snapshot with matching host, start URL, pages and links.");

        var stamp = source.CrawledAt;
        if (stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var date) ||
            date == default || stamp.GetString() is not ([.., 'Z'] or [.., '+' or '-', _, _, ':', _, _]))
            throw new InvalidDataException("Each crawledAt needs an explicit UTC offset.");

        var site = new UrlNormalizer(start);
        var pages = source.Pages.Where(p => !p.GscOnly && site.IsInternal(p.Url))
            .Select(p => new SnapshotPage
            {
                Url = p.Url, FinalUrl = p.FinalUrl, StatusCode = p.StatusCode,
                Indexable = p.Indexable, IndexableReason = p.IndexableReason, IndexableTarget = p.IndexableTarget,
                RobotsAllowed = p.RobotsAllowed, Error = p.Error, Http = p.Http, Document = p.Document,
                Canonical = p.Canonical, MetaRobots = p.MetaRobots, XRobotsTag = p.XRobotsTag,
                Title = p.Title, H1 = p.H1, OutboundLinks = p.OutboundLinks,
                LinkExtractionLimitReached = p.LinkExtractionLimitReached
            }).ToList();
        var urls = pages.Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        if (urls.Count != pages.Count || !urls.Contains(source.StartUrl))
            throw new InvalidDataException("Expected unique local page URLs including the crawl start.");

        var outgoing = source.Links.ToLookup(l => l.From);
        var incomplete = pages.Where(page =>
        {
            var links = outgoing[page.Url];
            return page.LinkExtractionLimitReached == true || page.OutboundLinks != links.Count() ||
                links.Sum(l => (long)l.Count) >= PageExtractor.LinkExtractionLimit ||
                links.Any(l => l.Count < 1 || !double.IsFinite(l.Weight) || l.Weight <= 0 ||
                    l.Region is not ("main" or "nav" or "header" or "footer" or "other"));
        }).Select(p => p.Url).ToHashSet();
        var run = new RunSnapshot
        {
            StartUrl = source.StartUrl, Host = source.Host, CrawledAt = date, Pages = pages,
            Links = source.Links.Where(l => urls.Contains(l.From) && urls.Contains(l.To)).ToList(),
            KeywordHits = source.KeywordHits?.Where(h => urls.Contains(h.Url)).ToList() ?? [],
            Duplicates = source.Duplicates?.Where(d => urls.Contains(d.Url) && urls.Contains(d.OtherUrl)).ToList() ?? [],
            EvidenceDirectory = RunSnapshotStore.EvidenceDirectory(path)
        };
        var id = new SnapshotId(run.StartUrl, date, Convert.ToHexString(sha.Hash!),
            pages.Count, run.Links.Count, incomplete.Count, source.Limits);
        var unverified = pages.Where(p => p.LinkExtractionLimitReached == null).Select(p => p.Url).ToHashSet();
        return new(id, domain, run, incomplete, unverified);
    }
}
