using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace PageRank_Crawler.Crawling;

public static class SitemapReader
{
    public static IReadOnlyList<string> ParseLocs(string xml)
    {
        var document = XDocument.Parse(xml);
        var root = document.Root;
        if (root == null)
            return [];

        var ns = root.Name.Namespace;
        return root.Descendants(ns + "loc")
            .Select(node => node.Value.Trim())
            .Where(value => value.Length > 0)
            .ToList();
    }

    public static bool IsIndex(string xml)
    {
        var document = XDocument.Parse(xml);
        return document.Root?.Name.LocalName.Equals("sitemapindex", StringComparison.OrdinalIgnoreCase) == true;
    }

    public static async Task<IReadOnlyList<string>> ReadAsync(
        HttpClient http,
        IEnumerable<string> sitemapUrls,
        UrlNormalizer normalizer,
        int maxUrls,
        string userAgent,
        ILogger logger,
        CancellationToken cancellationToken,
        Action<string, string, string, string>? alternate = null
    )
    {
        var pages = new List<string>();
        var seenSitemaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<(string Url, int Depth)>();
        foreach (var sitemap in sitemapUrls)
            pending.Enqueue((sitemap, 0));

        while (pending.Count > 0 && pages.Count < maxUrls)
        {
            var (url, depth) = pending.Dequeue();
            if (!seenSitemaps.Add(url) || depth > 3)
                continue;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Sitemap {Url} returned {Status}", url, (int)response.StatusCode);
                    continue;
                }

                var xml = await response
                    .Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                var xmlDoc = XDocument.Parse(xml);
                var root = xmlDoc.Root;
                if (root == null)
                    continue;
                var locs = root.Descendants(root.Name.Namespace + "loc")
                    .Select(x => x.Value.Trim())
                    .Where(x => x.Length > 0);
                if (root.Name.LocalName.Equals("sitemapindex", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var child in locs)
                        pending.Enqueue((child, depth + 1));
                    continue;
                }

                if (alternate != null)
                {
                    foreach (
                        var entry in xmlDoc
                            .Root?.Elements()
                            .Where(x => x.Name.LocalName == "url")
                            .Take(maxUrls)
                            ?? []
                    )
                    {
                        var source = normalizer.Normalize(
                            entry.Elements().FirstOrDefault(x => x.Name.LocalName == "loc")?.Value
                        );
                        if (source == null || !normalizer.IsInternal(source))
                            continue;
                        foreach (
                            var link in entry
                                .Elements(XName.Get("link", "http://www.w3.org/1999/xhtml"))
                                .Take(12)
                        )
                        {
                            var lang = (string?)link.Attribute("hreflang");
                            var target = (string?)link.Attribute("href");
                            if (
                                (string?)link.Attribute("rel") == "alternate"
                                && !string.IsNullOrWhiteSpace(lang)
                                && !string.IsNullOrWhiteSpace(target)
                            )
                                alternate(source, lang, target, url);
                        }
                    }
                }
                foreach (var loc in locs)
                {
                    var normalized = normalizer.Normalize(loc);
                    if (normalized == null || !normalizer.IsInternal(normalized))
                        continue;

                    pages.Add(normalized);
                    if (pages.Count >= maxUrls)
                        break;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read sitemap {Url}", url);
            }
        }

        logger.LogInformation("Sitemap listed {Count} internal URLs", pages.Count);
        return pages;
    }
}
