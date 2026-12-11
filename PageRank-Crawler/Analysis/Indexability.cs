using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public static class Indexability
{
    public static (bool Indexable, string Reason) Classify(PageSnapshot page)
    {
        if (!page.RobotsAllowed)
            return (false, "robots");

        if (page.StatusCode is >= 300 and < 400)
            return (false, "redirect");

        if (page.StatusCode != 200)
            return (false, page.StatusCode == 0 ? "not-crawled" : $"status-{page.StatusCode}");

        if (PageExtractor.HasDirective(page.MetaRobots, "noindex") || PageExtractor.HasDirective(page.XRobotsTag, "noindex"))
            return (false, "noindex");

        if (page.Canonical.Length > 0 && !page.Canonical.Equals(page.Url, StringComparison.Ordinal))
            return (false, "canonicalized");

        return (true, "indexable");
    }

    public static string Follow(string url, IReadOnlyDictionary<string, PageSnapshot> pages, bool includeCanonical)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = url;
        while (pages.TryGetValue(current, out var page) && seen.Add(current))
        {
            if (page.StatusCode is >= 300 and < 400 && page.FinalUrl.Length > 0 && !page.FinalUrl.Equals(current, StringComparison.Ordinal))
            {
                current = page.FinalUrl;
                continue;
            }

            if (includeCanonical && page.Canonical.Length > 0 && !page.Canonical.Equals(current, StringComparison.Ordinal))
            {
                current = page.Canonical;
                continue;
            }

            break;
        }

        return current;
    }
}
