using System.Text.Json;
using AngleSharp.Dom;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

internal static class DocumentCollector
{
    // Per collection. Browser extraction uses the same limits.
    internal const int Limit = 256;
    internal static readonly string[] MetaNames =
    [
        "robots", "googlebot", "googlebot-image", "description", "notranslate", "refresh", "google",
        "og:title", "og:image", "og:locale", "article:published_time", "article:modified_time",
        "al:android:package", "al:ios:app_store_id", "al:ios:bundle_id", "al:ios:url", "al:web:url", "apple-itunes-app"
    ];

    internal static DocumentEvidence Extract(IDocument doc, Uri requestUri)
    {
        var baseUri = Uri.TryCreate(requestUri, doc.QuerySelector("base[href]")?.GetAttribute("href"), out var declared)
            && declared.Scheme is "http" or "https" ? declared : requestUri;
        var evidence = new DocumentEvidence
        {
            BaseUri = EvidencePrivacy.StripUserInfo(baseUri.AbsoluteUri),
            Language = doc.DocumentElement?.GetAttribute("lang"),
            Charset = doc.QuerySelector("meta[charset]")?.GetAttribute("charset"),
            Direction = doc.DocumentElement?.GetAttribute("dir"),
            IsAmp = doc.DocumentElement?.HasAttribute("amp") == true || doc.DocumentElement?.HasAttribute("⚡") == true,
            ElementCount = doc.All.Length
        };
        evidence.DescriptionCaptureTruncated = doc.QuerySelectorAll("meta[name=description]").Any(m => (m.GetAttribute("content")?.Length ?? 0) > 1024);
        foreach (var meta in doc.QuerySelectorAll("meta"))
        {
            var name = meta.GetAttribute("name") ?? meta.GetAttribute("property") ?? "";
            if (MetaNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                Add(evidence.Metadata, name.ToLowerInvariant(), meta.GetAttribute("content"));
        }
        foreach (var el in doc.QuerySelectorAll("link[hreflang][href]"))
            Add(evidence.Alternates, el.GetAttribute("hreflang"), Resolve(el.GetAttribute("href")));
        foreach (var el in doc.QuerySelectorAll("h1,h2,h3,h4,h5,h6"))
            Add(evidence.Headings, el.LocalName, el.TextContent);
        foreach (var el in doc.QuerySelectorAll("img[src]"))
            Add(evidence.Images, Resolve(el.GetAttribute("src")), el.GetAttribute("alt"));
        foreach (var el in doc.QuerySelectorAll("[lang]")) Add(evidence.LanguageSpans, el.GetAttribute("lang"), null);
        foreach (var el in doc.QuerySelectorAll("main,header,footer,nav,article,p,[role]"))
        {
            var role = el.GetAttribute("role")?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
            var landmark = role is "banner" or "complementary" or "contentinfo" or "form" or "main" or "navigation" or "region" or "search";
            if (!landmark && el.LocalName is not ("main" or "header" or "footer" or "nav" or "article" or "p")) continue;
            var clone = (IElement)el.Clone(true);
            foreach (var hidden in clone.QuerySelectorAll("script,style,noscript,template")) hidden.Remove();
            Add(evidence.Regions, landmark ? "role=" + role : el.LocalName, clone.TextContent);
            if (evidence.Regions.Count >= Limit) { evidence.SampleLimitReached = true; break; }
        }
        foreach (var el in doc.QuerySelectorAll("a[href]"))
        {
            if (evidence.Anchors.Count >= Limit) { evidence.SampleLimitReached = true; break; }
            var target = Resolve(el.GetAttribute("href"));
            if (target.Length == 0) continue;
            evidence.Anchors.Add(new AnchorSample {
                Href = Short(target), Literal = Short(el.GetAttribute("href")), Text = Short(el.TextContent.Trim()),
                Rel = Short(el.GetAttribute("rel")), Left = Context(el.PreviousSibling, true), Right = Context(el.NextSibling, false),
                ImageUrls = el.QuerySelectorAll("img[src]").Take(8).Select(i => Short(Resolve(i.GetAttribute("src")))).ToArray()
            });
        }
        foreach (var el in doc.QuerySelectorAll("img[src]"))
        {
            if (evidence.ImageOccurrences.Count >= Limit) { evidence.SampleLimitReached = true; break; }
            evidence.ImageOccurrences.Add(new(Short(Resolve(el.GetAttribute("src"))), Short(el.GetAttribute("alt")),
                Short(el.Closest("figure")?.QuerySelector("figcaption")?.TextContent), null, Short(el.GetAttribute("srcset")),
                null, Short(Resolve(el.Closest("a[href]")?.GetAttribute("href")))));
        }
        foreach (var el in doc.QuerySelectorAll("a[name],h1[id],h2[id],h3[id],h4[id],h5[id],h6[id]"))
        {
            if (evidence.NamedAnchors.Count >= Limit) { evidence.SampleLimitReached = true; break; }
            evidence.NamedAnchors.Add(Short(string.IsNullOrEmpty(el.Id) ? el.GetAttribute("name") : el.Id));
        }
        foreach (var el in doc.QuerySelectorAll("time,[itemprop=datePublished],[itemprop=dateModified]"))
            Add(evidence.Dates, el.GetAttribute("itemprop") ?? "time", el.GetAttribute("datetime") ?? el.GetAttribute("content") ?? el.TextContent);
        foreach (var el in doc.QuerySelectorAll("link[rel][href]")) Add(evidence.LiteralLinks, el.GetAttribute("rel"), el.GetAttribute("href"));
        foreach (var el in doc.QuerySelectorAll("iframe[src],embed[src],object[data],video[src],source[src]"))
            Add(evidence.Embedded, el.LocalName, Resolve(el.GetAttribute("src") ?? el.GetAttribute("data")));
        foreach (var script in doc.QuerySelectorAll("script[type='application/ld+json']"))
        {
            try
            {
                using var json = JsonDocument.Parse(script.TextContent);
                Visit(json.RootElement);
            }
            catch (JsonException) { /* Invalid markup cannot establish a breadcrumb. */ }
        }
        evidence.Study.AddRange(Evidence.PublisherMarkup.Read(doc, baseUri));
        return evidence;

        static string Context(INode? node, bool tail)
        {
            if (node is IElement el && el.LocalName is "script" or "style" or "template" or "noscript") return "";
            var text = node?.TextContent ?? "";
            return tail ? text[Math.Max(0, text.Length - 120)..] : text[..Math.Min(120, text.Length)];
        }
        void Add(List<NamedValue> rows, string? name, string? value)
        {
            if (rows.Count >= Limit) { evidence.SampleLimitReached = true; return; }
            rows.Add(new NamedValue(Short(name), Short(value)));
        }
        string Resolve(string? href) => !string.IsNullOrWhiteSpace(href) && Uri.TryCreate(baseUri, href, out var target)
            && target.Scheme is "http" or "https" ? target.AbsoluteUri : "";
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in node.EnumerateArray()) Visit(child);
                return;
            }
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("@type", out var type) && HasBreadcrumbType(type)
                && node.TryGetProperty("itemListElement", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("item", out var item)) continue;
                    if (item.ValueKind == JsonValueKind.Object && !item.TryGetProperty("@id", out item)) continue;
                    if (item.ValueKind != JsonValueKind.String || Resolve(item.GetString()) is not { Length: > 0 } url) continue;
                    if (evidence.BreadcrumbTargets.Count >= Limit) { evidence.SampleLimitReached = true; break; }
                    evidence.BreadcrumbTargets.Add(Short(url));
                }
            }
            foreach (var property in node.EnumerateObject()) Visit(property.Value);
        }
    }

    private static bool HasBreadcrumbType(JsonElement type) => type.ValueKind switch
    {
        JsonValueKind.String => type.GetString() is "BreadcrumbList" or "https://schema.org/BreadcrumbList",
        JsonValueKind.Array => type.EnumerateArray().Any(HasBreadcrumbType),
        _ => false
    };

    internal static string Short(string? value)
    {
        value = EvidencePrivacy.StripUserInfo(value);
        return value[..Math.Min(value.Length, 1024)];
    }
}
