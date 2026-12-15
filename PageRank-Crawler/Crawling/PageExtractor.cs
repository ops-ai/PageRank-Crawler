using System.Text.Json;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

public sealed class ExtractedLink
{
    public string Href { get; set; } = "";

    public string Text { get; set; } = "";

    public string Rel { get; set; } = "";

    public string Region { get; set; } = "";
}

public sealed class ExtractedPage
{
    public string Title { get; set; } = "";

    public string MetaDescription { get; set; } = "";

    public string MetaRobots { get; set; } = "";

    public string Canonical { get; set; } = "";

    public string H1 { get; set; } = "";

    public List<string> Headings { get; set; } = [];

    public string VisibleText { get; set; } = "";

    public List<string> JsonLdTypes { get; set; } = [];

    public List<string> ImgAlts { get; set; } = [];

    public List<ExtractedLink> Links { get; set; } = [];
}

public static class PageExtractor
{
    public const string BrowserScript = """
        () => {
          const clean = (value) => (value || '').replace(/[\r\n\t]+/g, ' ').replace(/\s+/g, ' ').trim();
          const regionOf = (el) => {
            let node = el;
            while (node) {
              const name = (node.tagName || '').toLowerCase();
              if (name === 'nav') return 'nav';
              if (name === 'header') return 'header';
              if (name === 'footer') return 'footer';
              if (name === 'main' || name === 'article') return 'main';
              const role = ((node.getAttribute && node.getAttribute('role')) || '').toLowerCase();
              if (role === 'main') return 'main';
              node = node.parentElement;
            }
            return 'other';
          };
          const meta = (name) => {
            const el = Array.from(document.querySelectorAll('meta')).find(m => (m.getAttribute('name') || '').toLowerCase() === name);
            return el ? (el.getAttribute('content') || '') : '';
          };
          const h1 = clean((document.querySelector('h1') || {}).textContent);
          const headings = Array.from(document.querySelectorAll('h2,h3,h4,h5,h6')).map(h => clean(h.textContent)).filter(Boolean);
          const links = Array.from(document.querySelectorAll('a[href]')).slice(0, 2000).map(a => ({
            href: a.href || '',
            text: clean(a.textContent).slice(0, 300),
            rel: a.getAttribute('rel') || '',
            region: regionOf(a)
          }));
          const types = new Set();
          const collect = (node) => {
            if (!node || typeof node !== 'object') return;
            if (Array.isArray(node)) { node.forEach(collect); return; }
            const kind = node['@type'];
            if (typeof kind === 'string') types.add(kind);
            else if (Array.isArray(kind)) kind.forEach(item => { if (typeof item === 'string') types.add(item); });
            if (node['@graph']) collect(node['@graph']);
          };
          Array.from(document.querySelectorAll('script[type="application/ld+json"]')).forEach(script => {
            try { collect(JSON.parse(script.textContent || '')); } catch (error) {}
          });
          const imgAlts = Array.from(document.querySelectorAll('img[alt]')).map(img => clean(img.alt)).filter(Boolean);
          let visible = '';
          if (document.body) {
            const clone = document.body.cloneNode(true);
            clone.querySelectorAll('script,style,noscript,template').forEach(node => node.remove());
            visible = clean(clone.innerText || clone.textContent || '');
          }
          if (visible.length > 200000) visible = visible.slice(0, 200000);
          const canonicalEl = document.querySelector('link[rel="canonical"]');
          return JSON.stringify({
            title: clean(document.title),
            metaDescription: clean(meta('description')),
            metaRobots: clean(meta('robots')),
            canonical: canonicalEl ? (canonicalEl.href || canonicalEl.getAttribute('href') || '') : '',
            h1,
            headings,
            visibleText: visible,
            jsonLdTypes: Array.from(types),
            imgAlts,
            links
          });
        }
        """;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static ExtractedPage FromJson(string json)
    {
        return JsonSerializer.Deserialize<ExtractedPage>(json, JsonOptions) ?? new ExtractedPage();
    }

    public static ExtractedPage FromHtml(string html, Uri baseUri)
    {
        var parser = new HtmlParser();
        var document = parser.ParseDocument(html ?? "");
        var page = new ExtractedPage
        {
            Title = Collapse(document.Title),
            MetaDescription = Collapse(MetaContent(document, "description")),
            MetaRobots = Collapse(MetaContent(document, "robots")),
            H1 = Collapse(document.QuerySelector("h1")?.TextContent)
        };

        var canonical = document.QuerySelectorAll("link")
            .FirstOrDefault(link => (link.GetAttribute("rel") ?? "").Contains("canonical", StringComparison.OrdinalIgnoreCase))?
            .GetAttribute("href");
        page.Canonical = Resolve(canonical, baseUri);

        page.Headings = document.QuerySelectorAll("h2,h3,h4,h5,h6")
            .Select(heading => Collapse(heading.TextContent))
            .Where(text => text.Length > 0)
            .ToList();

        page.ImgAlts = document.QuerySelectorAll("img")
            .Select(img => Collapse(img.GetAttribute("alt")))
            .Where(text => text.Length > 0)
            .ToList();

        page.JsonLdTypes = ReadJsonLdTypes(document);
        page.VisibleText = VisibleText(document);
        page.Links = document.QuerySelectorAll("a")
            .Select(anchor => new ExtractedLink
            {
                Href = Resolve(anchor.GetAttribute("href"), baseUri),
                Text = Collapse(anchor.TextContent),
                Rel = anchor.GetAttribute("rel") ?? "",
                Region = Region(anchor)
            })
            .Where(link => link.Href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || link.Href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Take(2000)
            .ToList();

        return page;
    }

    public static List<SnapshotLink> AggregateLinks(
        string sourceUrl,
        ExtractedPage rendered,
        ExtractedPage? raw,
        bool pageNofollow,
        UrlNormalizer normalizer)
    {
        var rawUrls = new HashSet<string>(StringComparer.Ordinal);
        if (raw != null)
        {
            foreach (var link in raw.Links)
            {
                var normalized = normalizer.Normalize(link.Href, Safe(sourceUrl));
                if (normalized != null)
                    rawUrls.Add(normalized);
            }
        }

        var grouped = new Dictionary<string, SnapshotLink>(StringComparer.Ordinal);
        foreach (var link in rendered.Links)
        {
            var target = normalizer.Normalize(link.Href, Safe(sourceUrl));
            if (target == null || target == sourceUrl)
                continue;

            var nofollow = pageNofollow || HasNofollow(link.Rel);
            if (!grouped.TryGetValue(target, out var existing))
            {
                grouped[target] = new SnapshotLink
                {
                    From = sourceUrl,
                    To = target,
                    External = !normalizer.IsInternal(target),
                    Nofollow = nofollow,
                    Region = link.Region,
                    AnchorText = TrimAnchor(link.Text),
                    InRawHtml = rawUrls.Contains(target),
                    Count = 1,
                    Weight = RegionWeight(link.Region)
                };
                continue;
            }

            existing.Count++;
            existing.InRawHtml |= rawUrls.Contains(target);
            existing.Nofollow &= nofollow;
            if (RegionRank(link.Region) > RegionRank(existing.Region))
            {
                existing.Region = link.Region;
                existing.Weight = RegionWeight(link.Region);
            }

            if (!string.IsNullOrWhiteSpace(link.Text) && !existing.AnchorText.Contains(link.Text, StringComparison.OrdinalIgnoreCase))
                existing.AnchorText = TrimAnchor(existing.AnchorText.Length == 0 ? link.Text : existing.AnchorText + " | " + link.Text);
        }

        return grouped.Values.ToList();
    }

    public static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        return text.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public static bool HasDirective(string? value, string directive)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        return value.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals(directive, StringComparison.OrdinalIgnoreCase)
                || token.Equals("none", StringComparison.OrdinalIgnoreCase) && directive is "noindex" or "nofollow");
    }

    public static double RegionWeight(string? region) => region switch
    {
        "main" => 1.0,
        "nav" => 0.4,
        "header" => 0.3,
        "footer" => 0.15,
        _ => 0.5
    };

    private static int RegionRank(string? region) => region switch
    {
        "main" => 5,
        "other" => 4,
        "nav" => 3,
        "header" => 2,
        "footer" => 1,
        _ => 4
    };

    private static bool HasNofollow(string rel)
    {
        return rel.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals("nofollow", StringComparison.OrdinalIgnoreCase)
                || token.Equals("sponsored", StringComparison.OrdinalIgnoreCase)
                || token.Equals("ugc", StringComparison.OrdinalIgnoreCase));
    }

    private static string TrimAnchor(string text) => text.Length <= 300 ? text : text[..300];

    private static Uri Safe(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : new Uri("https://localhost/");

    private static string MetaContent(IDocument document, string name)
    {
        foreach (var meta in document.QuerySelectorAll("meta"))
        {
            if ((meta.GetAttribute("name") ?? "").Equals(name, StringComparison.OrdinalIgnoreCase))
                return meta.GetAttribute("content") ?? "";
        }

        return "";
    }

    private static string Resolve(string? href, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(href))
            return "";

        return Uri.TryCreate(baseUri, href.Trim(), out var uri) ? uri.AbsoluteUri : "";
    }

    private static string Region(IElement element)
    {
        for (var node = element.ParentElement; node != null; node = node.ParentElement)
        {
            var name = node.LocalName;
            if (name is "nav") return "nav";
            if (name is "header") return "header";
            if (name is "footer") return "footer";
            if (name is "main" or "article") return "main";
            if ((node.GetAttribute("role") ?? "").Equals("main", StringComparison.OrdinalIgnoreCase))
                return "main";
        }

        return "other";
    }

    private static string VisibleText(IDocument document)
    {
        if (document.Body == null)
            return "";

        foreach (var element in document.Body.QuerySelectorAll("script, style, noscript, template").ToArray())
            element.Remove();

        var text = Collapse(document.Body.TextContent);
        return text.Length <= 200_000 ? text : text[..200_000];
    }

    private static List<string> ReadJsonLdTypes(IDocument document)
    {
        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var script in document.QuerySelectorAll("script"))
        {
            var type = script.GetAttribute("type");
            if (!string.Equals(type, "application/ld+json", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                using var json = JsonDocument.Parse(script.TextContent);
                CollectTypes(json.RootElement, types);
            }
            catch (JsonException)
            {
                // Invalid structured data is reported by its absence.
            }
        }

        return types.OrderBy(type => type, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectTypes(JsonElement element, HashSet<string> types)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("@type", out var typeProperty))
                    AddType(typeProperty, types);
                if (element.TryGetProperty("@graph", out var graph))
                    CollectTypes(graph, types);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    CollectTypes(item, types);
                break;
        }
    }

    private static void AddType(JsonElement element, HashSet<string> types)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString();
            if (!string.IsNullOrWhiteSpace(value))
                types.Add(value);
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                AddType(item, types);
        }
    }

    private static string Collapse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        return string.Join(' ', value.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }
}
