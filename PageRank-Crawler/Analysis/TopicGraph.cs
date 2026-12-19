using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record TopicGraph(SnapshotPage[] Pages, SnapshotLink[] Links, bool Preview)
{
    public static TopicGraph Build(RunSnapshot snapshot, bool editorial)
    {
        var html = snapshot.Pages.Where(IsCandidate).ToArray();
        var preview = !html.Any(p => p.Indexable) && html.Any(p => p.IndexableReason == "noindex");
        var pages = html.Where(p => preview ? p.IndexableReason == "noindex" : p.Indexable)
            .OrderBy(p => p.Url, StringComparer.Ordinal).ToArray();
        var nodes = pages.Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var sources = pages.Where(p => !PageExtractor.HasDirective(p.MetaRobots, "nofollow")
                && !PageExtractor.HasDirective(p.XRobotsTag, "nofollow"))
            .Select(p => p.Url).ToHashSet(StringComparer.Ordinal);

        // A repeated menu or several placements do not give the pair additional votes.
        var pairs = new Dictionary<(string, string), SnapshotLink>();
        foreach (var link in snapshot.Links)
        {
            if (link.External || link.Nofollow || link.From == link.To || !double.IsFinite(link.Weight)
                || link.Weight <= 0 || !sources.Contains(link.From) || !nodes.Contains(link.To)
                || (editorial && link.Region != "main")) continue;
            var key = (link.From, link.To);
            if (!pairs.TryGetValue(key, out var prior) || prior.Weight < link.Weight)
                pairs[key] = link;
        }
        return new(pages, pairs.Values.OrderBy(l => l.From, StringComparer.Ordinal)
            .ThenBy(l => l.To, StringComparer.Ordinal).ToArray(), preview);
    }

    private static bool IsCandidate(SnapshotPage page)
    {
        if (page.GscOnly || page.StatusCode != 200 || !page.RobotsAllowed || !string.IsNullOrEmpty(page.Error))
            return false;
        // Legacy snapshots did not record MIME type.
        var media = page.Http?.MediaType?.Split(';', 2)[0].Trim();
        return string.IsNullOrEmpty(media) || media.Equals("text/html", StringComparison.OrdinalIgnoreCase)
            || media.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }
}
