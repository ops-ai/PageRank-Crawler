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
    public DocumentEvidence? Evidence { get; set; }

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

    // Both raw and browser extraction truncate this list before aggregation
    // drops self-links and unsupported URLs.
    internal bool LinkExtractionLimitReached => Links.Count >= PageExtractor.LinkExtractionLimit;
}

public static class PageExtractor
{
    internal const int LinkExtractionLimit = 2000;
    private static readonly Lazy<string> BrowserCollector = new(() =>
    {
        using var stream = typeof(PageExtractor).Assembly.GetManifestResourceStream(
            "PhaseTwoBrowser"
        )!;
        using var reader = new StreamReader(stream);
        return BrowserTemplate
            .Replace("/* link cap */", LinkExtractionLimit.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("/* phase two */", reader.ReadToEnd(), StringComparison.Ordinal);
    });
    public static string BrowserScript => BrowserCollector.Value;
    private const string BrowserTemplate = """
        (inspectPixels = false) => {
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
          const links = Array.from(document.querySelectorAll('a[href]')).slice(0, /* link cap */).map(a => ({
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
            visible = clean(document.body.innerText);
          }
          if (visible.length > 200000) visible = visible.slice(0, 200000);
          const canonicalEl = document.querySelector('link[rel="canonical"]');
          const limit = 256;
          let limited = false;
          const take = (elements) => {
            if (elements.length > limit) limited = true;
            return Array.from(elements).slice(0, limit);
          };
          const short = value => (value || '').replace(/(\/\/)[^\s/?#<>]*@/g,'$1').slice(0, 1024);
          const pair = (name, value) => ({name: short(name), value: short(value)});
          const httpUrl = value => {
            try {
              const u = new URL(value, document.baseURI);
              return ['http:', 'https:'].includes(u.protocol) ? u.href : '';
            } catch { return ''; }
          };
          const metadataNames = new Set(['robots','googlebot','googlebot-image','description','notranslate','refresh','google','og:title','og:image','og:locale','article:published_time','article:modified_time','al:android:package','al:ios:app_store_id','al:ios:bundle_id','al:ios:url','al:web:url','apple-itunes-app']);
          const metadata = take(Array.from(document.querySelectorAll('meta')).filter(m => metadataNames.has((m.name || m.getAttribute('property') || '').toLowerCase())))
            .map(m => pair((m.name || m.getAttribute('property')).toLowerCase(),m.content));
          // UTF-8 offsets in concatenated rendered text nodes, with no inserted separators.
          const offsets = new Map(), blocks = new Map(), encoder = new TextEncoder();
          const blockOf = e => e.closest('p,li,td,th,div,main,article,section,nav,footer,header,body');
          const sampledAnchors = take(document.querySelectorAll('a[href]'));
          for (const a of sampledAnchors) {
            const block = blockOf(a);
            if (block) blocks.set(block, {parts:[], length:0});
          }
          const walker = document.createTreeWalker(document.body || document.documentElement, NodeFilter.SHOW_TEXT);
          let bytePos = 0;
          for (let node; (node = walker.nextNode());) {
            const el = node.parentElement;
            if (!el || el.closest('script,style,noscript,template') || !el.checkVisibility({visibilityProperty:true})) continue;
            const length = encoder.encode(node.data).length, a = el.closest('a[href]');
            const block = blocks.get(blockOf(el));
            if (a && (offsets.has(a) || offsets.size < limit)) {
              const span = offsets.get(a) || [bytePos,0,block?.length,block?.length];
              if (block) span[3] = block.length + node.data.length;
              span[1] += length; offsets.set(a,span);
            }
            if (block) {
              if (block.length < 200000) block.parts.push(node.data.slice(0,200000-block.length));
              block.length += node.data.length;
            }
            bytePos += length;
          }
          for (const block of blocks.values()) block.text = block.parts.join('');
          const context = (a, left) => {
            const position = offsets.get(a)?.[left ? 2 : 3], text = blocks.get(blockOf(a))?.text;
            if (position == null || text == null || position > text.length) return null;
            return clean(left ? text.slice(Math.max(0,position-120), position) : text.slice(position,position+120));
          };
          const anchors = sampledAnchors.filter(a => httpUrl(a.getAttribute('href'))).map(a => ({
            href: short(a.href), literal: short(a.getAttribute('href')), text: short(clean(a.innerText || a.textContent)),
            textByteOffset: offsets.get(a)?.[0] ?? null, textByteLength: offsets.get(a)?.[1] ?? null,
            rel: short(a.rel), region: regionOf(a), fontPx: parseFloat(getComputedStyle(a).fontSize) || null,
            left: context(a,true), right: context(a,false),
            imageUrls: Array.from(a.querySelectorAll('img[src]')).slice(0,8).map(i => short(i.currentSrc || i.src))
          }));
          const breadcrumbTargets = [];
          function breadcrumbs(node) {
            if (!node || typeof node !== 'object') return;
            if ([node['@type']].flat().some(t => t === 'BreadcrumbList' || t === 'https://schema.org/BreadcrumbList')) {
              for (const entry of Array.isArray(node.itemListElement) ? node.itemListElement : []) {
                const item = entry?.item;
                const value = typeof item === 'string' ? item : item?.['@id'];
                if (breadcrumbTargets.length >= limit) { limited = true; break; }
                if (value && httpUrl(value)) breadcrumbTargets.push(short(httpUrl(value)));
              }
            }
            Object.values(node).forEach(breadcrumbs);
          }
          for (const el of document.querySelectorAll('script[type="application/ld+json"]')) {
            try { breadcrumbs(JSON.parse(el.textContent)); } catch {}
          }
          const sections = take(document.querySelectorAll('h1,h2,h3,h4,h5,h6')).map(h => {
            const region = h.closest('section,article');
            return {id: short(h.id), level: Number(h.tagName[1]), heading: short(clean(h.innerText)),
              passage: short(clean((region || h.nextElementSibling)?.innerText)), heightPx: (region || h).getBoundingClientRect().height};
          });
          const resources = take(performance.getEntriesByType('resource')).filter(r => httpUrl(r.name)).map(r => {
            const detailed = new URL(r.name).origin === location.origin || r.responseStart > 0;
            return {url: short(r.name), kind: r.initiatorType, durationMs:r.duration,
              transferBytes: detailed ? r.transferSize : null, encodedBodyBytes: detailed ? r.encodedBodySize : null,
              decodedBodyBytes: detailed ? r.decodedBodySize : null, status: r.responseStatus || null};
          });
          const paragraphs = take(document.querySelectorAll('p'));
          let weightedSize = 0, words = 0;
          for (const el of paragraphs) {
            const count = clean(el.innerText).split(' ').filter(Boolean).length;
            weightedSize += count * parseFloat(getComputedStyle(el).fontSize); words += count;
          }
          const roles = new Set(['banner','complementary','contentinfo','form','main','navigation','region','search']);
          const regions = [];
          for (const el of document.querySelectorAll('main,header,footer,nav,article,p,[role]')) {
            const role = (el.getAttribute('role') || '').trim().toLowerCase().split(/\s+/)[0];
            if (!roles.has(role) && !el.matches('main,header,footer,nav,article,p')) continue;
            if (regions.length === limit) { limited = true; break; }
            regions.push(pair(roles.has(role) ? 'role='+role : el.localName, clean(el.innerText)));
          }
          /* phase two */
          const evidence = {
            study,
            namedAnchors: take(document.querySelectorAll("a[name],h1[id],h2[id],h3[id],h4[id],h5[id],h6[id]")).map(e => short(e.id || e.name)),
            dates: take(document.querySelectorAll('time,[itemprop="datePublished"],[itemprop="dateModified"]'))
              .map(e => pair(e.getAttribute('itemprop') || 'time', e.dateTime || e.content || clean(e.innerText))),
            literalLinks: take(document.querySelectorAll('link[rel][href]')).map(e => pair(e.rel,e.getAttribute('href'))),
            imageOccurrences: take(document.images).map(i => ({url: short(i.currentSrc || i.src),alt:short(i.alt),
              caption: short(clean(i.closest('figure')?.querySelector('figcaption')?.innerText)),
              context: short(clean(i.parentElement?.innerText).slice(0,240)),srcset:short(i.srcset),link:short(i.closest('a[href]')?.href),
              visible: i.checkVisibility({visibilityProperty:true,opacityProperty:true}) && i.getBoundingClientRect().width > 0 && i.getBoundingClientRect().height > 0})),
            language: document.documentElement.lang || null, charset: document.characterSet, baseUri: short(document.baseURI),
            direction: getComputedStyle(document.documentElement).direction, isAmp: document.documentElement.matches('[amp],[⚡]'),
            elementCount: document.getElementsByTagName('*').length, metadata, anchors, sections, resources, breadcrumbTargets,
            headings: sections.map(s => pair('h'+s.level,s.heading)), meanTokenFontPx: words ? weightedSize/words : null,
            images: take(document.images).map(i => pair(i.currentSrc || i.src,i.alt)),
            alternates: take(document.querySelectorAll('link[hreflang][href]')).map(l => pair(l.hreflang,l.href)),
            languageSpans: take(document.querySelectorAll('[lang]')).map(e => pair(e.lang,clean(e.innerText))),
            regions,
            embedded: take(document.querySelectorAll('iframe[src],embed[src],object[data],video[src],source[src]')).map(e => pair(e.localName,httpUrl(e.src || e.data))),
            descriptionCaptureTruncated: Array.from(document.querySelectorAll("meta[name=description]")).some(m => m.content.length > 1024),
            sampleLimitReached: limited
          };
          return JSON.stringify({
            evidence,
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
            Evidence = DocumentCollector.Extract(document, baseUri),
            Title = Collapse(document.Title),
            MetaDescription = Collapse(MetaContent(document, "description")),
            MetaRobots = Collapse(MetaContent(document, "robots")),
            H1 = Collapse(document.QuerySelector("h1")?.TextContent)
        };

        if (Uri.TryCreate(page.Evidence!.BaseUri, UriKind.Absolute, out var declaredBase)) baseUri = declaredBase;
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
            .Take(LinkExtractionLimit)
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

        var grouped = new Dictionary<(string Target, string Region, bool Nofollow), SnapshotLink>();
        foreach (var link in rendered.Links)
        {
            var target = normalizer.Normalize(link.Href, Safe(sourceUrl));
            if (target == null || target == sourceUrl)
                continue;

            var nofollow = pageNofollow || HasNofollow(link.Rel);
            var key = (target, link.Region, nofollow);
            if (!grouped.TryGetValue(key, out var existing))
            {
                grouped[key] = new SnapshotLink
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
            if (!string.IsNullOrWhiteSpace(link.Text) && !existing.AnchorText.Contains(link.Text, StringComparison.OrdinalIgnoreCase))
                existing.AnchorText = TrimAnchor(existing.AnchorText.Length == 0 ? link.Text : existing.AnchorText + " | " + link.Text);
        }

        // Preserve one vote per URL pair. A nofollow placement cannot lend its
        // weight or region to a followed link elsewhere on the same page.
        var result = new List<SnapshotLink>();
        foreach (var group in grouped.Values.GroupBy(link => link.To, StringComparer.Ordinal))
        {
            var best = group.OrderBy(link => link.Nofollow).ThenByDescending(link => RegionRank(link.Region)).First();
            if (group.Count() > 1)
            {
                best.Placements = group.Select(link => new LinkPlacement(
                    link.Region, link.Nofollow, link.AnchorText, link.Count, link.Weight)).ToList();
                best.Count = group.Sum(link => link.Count);
                best.AnchorText = TrimAnchor(string.Join(" | ", group.Select(link => link.AnchorText)
                    .Where(text => text.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase)));
            }
            result.Add(best);
        }
        return result;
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

        // Static HTML lacks layout. Separate known block boundaries so adjacent headings and paragraphs
        // do not become one synthetic token in raw-versus-rendered comparisons.
        foreach (var block in document.Body.QuerySelectorAll("address,article,aside,blockquote,br,div,footer,h1,h2,h3,h4,h5,h6,header,li,main,nav,p,section,table,tr"))
        {
            block.Before(document.CreateTextNode(" "));
            block.After(document.CreateTextNode(" "));
        }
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

        var buffer = new char[value.Length];
        var length = 0;
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (character is ' ' or '\n' or '\r' or '\t')
            {
                pendingSpace = length > 0;
                continue;
            }

            if (pendingSpace)
            {
                buffer[length++] = ' ';
                pendingSpace = false;
            }

            buffer[length++] = character;
        }

        return length == 0 ? "" : new string(buffer, 0, length);
    }
}
