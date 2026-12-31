using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed class CrawlEvidence(CrawlResult crawl)
{
    private readonly Dictionary<string, PageSnapshot> _compact = crawl.Pages
        .ToDictionary(page => page.Url, StringComparer.Ordinal);

    public PageSnapshot Resolve(string url)
    {
        if (!_compact.TryGetValue(url, out var compact))
            return new PageSnapshot { Url = url };

        return PageSpillStore.Resolve(crawl, compact);
    }

    public PageSnapshot Compact(string url)
        => _compact.TryGetValue(url, out var compact) ? compact : new PageSnapshot { Url = url };
}
