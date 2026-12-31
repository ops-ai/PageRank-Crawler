using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Evidence;

internal static class PhaseTwoAnalysis
{
    internal static void Apply(RunSnapshot run, UrlNormalizer normalizer, string? ownerFile = null, Func<string, PageSnapshot>? resolve = null, string? runDirectory = null)
    {
        var owners = OwnerRecords(ownerFile, normalizer);
        var pages = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        foreach (var page in run.Pages)
        {
            if (resolve != null)
            {
                var loaded = resolve(page.Url);
                page.Document = loaded.Document;
                page.Study = [.. loaded.Study];
                page.Http ??= loaded.Http;
                page.Navigation ??= loaded.Navigation;
            }
            var doc = page.Document?.Rendered ?? page.Document?.Raw;
            if (doc == null && page.Http == null)
            {
                if (resolve != null)
                    page.Document = null;
                continue;
            }
            if (page.Http is { BodyTruncated: false, DecodedBytesRead: { } length })
            {
                var entity = EvidenceRecord.At(
                    "documentBody",
                    page.Url,
                    "complete decoded HTTP entity"
                );
                entity.Put("bytes", length);
                page.Study.Add(entity);
            }
            var owner = owners.GetValueOrDefault(page.Url);
            if (owner != null)
                page.Study.Add(owner);
            foreach (
                var repr in new[]
                {
                    page.Document?.Raw,
                    page.Document?.Rendered,
                }.OfType<DocumentEvidence>()
            )
                PublisherAnalysis.Analyze(page, repr, repr.Study, owner);
            var rows = doc?.Study ?? [];
            var requests = rows.Where(r => r.Kind == "request").ToList();
            var isMobile = page.Document?.Rendered != null;
            foreach (var row in requests)
            {
                row.Put("mobileUa", isMobile ? true : null);
                var kind = row.Values.GetValueOrDefault("kind");
                row.Put("criticalCandidate", kind is "Stylesheet" or "Script" or "Font");
                if (row.Values.TryGetValue("header.cache-control", out var cc))
                    row.Put("cacheControl", cc);
                foreach (var h in row.Values.Where(k => k.Key.StartsWith("header.")).ToList())
                {
                    var r = EvidenceRecord.At(
                        "responseHeader",
                        row.Subject,
                        "Chrome response header"
                    );
                    r.Put("name", h.Key[7..]);
                    r.Put("value", h.Value);
                    page.Study.Add(r);
                }
            }
            if (page.Document?.Rendered != null)
            {
                var b = EvidenceRecord.At(
                    "browser",
                    page.Url,
                    "mobile page navigation; observed sample"
                );
                b.Put(
                    "eventCaptureCapped",
                    rows.FirstOrDefault(r => r.Kind == "browserCapture")
                        ?.Values.GetValueOrDefault("capped")
                );
                b.Put("url", page.Document.BrowserUrl);
                b.Put("title", page.Title);
                b.Put(
                    "engine",
                    rows.FirstOrDefault(r => r.Kind == "render" && r.Values.ContainsKey("engine"))
                        ?.Values.GetValueOrDefault("engine")
                );
                b.Put("exceptions", rows.Count(r => r.Kind == "exception"));
                b.Put(
                    "failedRequests",
                    requests.Count(r => r.Values.GetValueOrDefault("state") == "failed")
                );
                b.Put(
                    "renderObservedAtUsec",
                    rows.FirstOrDefault(r =>
                            r.Kind == "render" && r.Values.ContainsKey("observedAtUsec")
                        )
                        ?.Values.GetValueOrDefault("observedAtUsec")
                );
                b.Put(
                    "signature",
                    page.Study.FirstOrDefault(r => r.Kind == "fingerprint")
                        ?.Values.GetValueOrDefault("rendered")
                );
                page.Study.Add(b);
                if (b.Values.TryGetValue("exceptions", out var count))
                {
                    var r = EvidenceRecord.At("exception", page.Url, "sampled runtime events");
                    r.Put("count", count);
                    page.Study.Add(r);
                }
                var sizes = EvidenceRecord.At("resources", page.Url, "bounded CDP request sample");
                var images = requests
                    .Where(r => r.Values.GetValueOrDefault("kind") == "Image")
                    .ToList();
                bool Complete(EvidenceRecord r) =>
                    r.Values.GetValueOrDefault("state") == "finished"
                    && int.TryParse(r.Values.GetValueOrDefault("status"), out var s)
                    && s is >= 200 and < 300
                    && long.TryParse(r.Values.GetValueOrDefault("bodyBytes"), out var length)
                    && length > 0;
                sizes.Put("numResources", requests.Count);
                sizes.Put("numImages", images.Count);
                sizes.Put("numResourcesWithContent", requests.Count(Complete));
                sizes.Put("numImagesWithContent", images.Count(Complete));
                var urls = requests
                    .Select(r => r.Values.GetValueOrDefault("url"))
                    .OfType<string>()
                    .ToHashSet();
                sizes.Put("distinctUrls", urls.Count);
                sizes.Put("observedAt", run.CrawledAt);
                var transfers = requests
                    .Where(r => r.Values.ContainsKey("transferBytes"))
                    .ToArray();
                if (transfers.Length > 0)
                    sizes.Put(
                        "transferBytes",
                        transfers.Sum(r =>
                            double.TryParse(
                                r.Values["transferBytes"],
                                CultureInfo.InvariantCulture,
                                out var n
                            )
                                ? n
                                : 0
                        )
                    );
                var timings = doc!.Resources.Where(r => r.DecodedBodyBytes.HasValue).ToList();
                if (timings.Count > 0)
                    sizes.Put("decodedBytes", timings.Sum(r => r.DecodedBodyBytes!.Value));
                var missed = doc
                    .Embedded.Select(e => e.Value)
                    .Concat(doc.Images.Select(i => i.Name))
                    .Where(u => u.Length > 0 && !urls.Contains(u))
                    .Distinct()
                    .Take(8);
                sizes.Put("unobserved", string.Join(" | ", missed));
                page.Study.Add(sizes);
                foreach (
                    var g in requests
                        .Where(r =>
                            Uri.TryCreate(
                                r.Values.GetValueOrDefault("url"),
                                UriKind.Absolute,
                                out _
                            )
                        )
                        .GroupBy(r => new Uri(r.Values["url"]).IdnHost)
                )
                {
                    var h = EvidenceRecord.At("resourceHost", g.Key, "sampled requests");
                    h.Put("host", g.Key);
                    h.Put("count", g.Count());
                    page.Study.Add(h);
                }
            }
            if (
                page.StatusCode >= 400
                || Regex.IsMatch(
                    page.Title,
                    @"\b(404|page not found|server error)\b",
                    RegexOptions.IgnoreCase
                )
            )
            {
                var error = EvidenceRecord.At("browser", page.Url, "HTTP status and title");
                error.Put("errorEvidence", $"{page.StatusCode} {page.Title}");
                page.Study.Add(error);
            }
            var redirect = EvidenceRecord.At("redirect", page.Url, "raw HTTP / browser navigation");
            redirect.Put("browserUrl", page.Navigation?.Mobile ?? page.Document?.BrowserUrl);
            redirect.Put("rawUrl", page.Http != null ? page.FinalUrl : null);
            redirect.Put("delay", page.Http?.RefreshDelaySeconds);
            var refresh = page
                .Document?.Raw?.Metadata.FirstOrDefault(m => m.Name == "refresh")
                ?.Value;
            redirect.Put("rawMeta", refresh);
            if (
                refresh != null
                && double.TryParse(refresh.Split(';')[0], CultureInfo.InvariantCulture, out var sec)
            )
                redirect.Put("delay", sec);
            var nav = page.Document?.BrowserNavigations.FirstOrDefault();
            redirect.Put(
                "type",
                nav?.Name
                    ?? (
                        page.Redirects.Count > 0 ? "HTTP"
                        : refresh != null ? "meta refresh"
                        : null
                    )
            );
            if (nav != null)
                redirect.Put("isRenderingRedirect", true);
            if (page.Http?.ResponseHeaders.TryGetValue("Content-Disposition", out var cd) == true)
                redirect.Put(
                    "isDownload",
                    cd.Any(x => x.StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
                );
            if (page.Error.Contains("ERR_TOO_MANY_REDIRECTS", StringComparison.Ordinal))
                redirect.Put("limitObserved", true);
            if (
                page.Document?.BrowserUrl is { } final
                && requests.LastOrDefault(r =>
                    r.Values.GetValueOrDefault("kind") == "Document"
                    && r.Values.GetValueOrDefault("url") == final
                )
                    is { } documentRequest
            )
                redirect.Put(
                    "targetContentDownloaded",
                    documentRequest.Values.GetValueOrDefault("state") == "finished"
                );
            page.Study.Add(redirect);
            foreach (var e in rows.Where(r => r.Kind.StartsWith("iptc")))
            {
                var r = EvidenceRecord.At("rights", e.Subject, e.Source);
                PublisherAnalysis.Rights(r, e);
                if (r.Values.Count > 0)
                    page.Study.Add(r);
            }
            foreach (var media in rows.Where(r => r.Kind is "media" or "image"))
            {
                if (media.Kind == "media" && media.Values.GetValueOrDefault("kind") != "video")
                    continue;
                if (media.Kind == "media")
                {
                    var video = EvidenceRecord.At("video", media.Subject, media.Source);
                    video.Put("url", media.Subject);
                    video.Put("lang", media.Values.GetValueOrDefault("lang"));
                    if (
                        double.TryParse(
                            media.Values.GetValueOrDefault("durationSec"),
                            CultureInfo.InvariantCulture,
                            out var seconds
                        )
                    )
                        video.Put("durationMs", seconds * 1000);
                    page.Study.Add(video);
                }
                media.Put("url", media.Subject);
                if (
                    media.Kind == "media"
                    && double.TryParse(
                        media.Values.GetValueOrDefault("durationSec"),
                        CultureInfo.InvariantCulture,
                        out var duration
                    )
                )
                    media.Put("durationMs", duration * 1000);
            }
            foreach (var app in page.Study.Where(r => r.Kind == "software"))
            {
                foreach (
                    var key in new[]
                    {
                        "vendorUrl",
                        "screenUrlHref",
                        "iconUrlHref",
                        "screenUrlThumbnail",
                        "iconUrlThumbnail",
                    }
                )
                {
                    if (
                        !app.Values.TryGetValue(key, out var href)
                        || normalizer.Normalize(href, new Uri(page.Url)) is not { } resolved
                    )
                        continue;
                    app.Put(key, resolved);
                    if (pages.TryGetValue(resolved, out var target) && target.StatusCode > 0)
                    {
                        app.Put(key + "Status", target.StatusCode);
                        if (
                            key == "vendorUrl"
                            && target.StatusCode is >= 200 and < 300
                            && target.Canonical.Length > 0
                        )
                            app.Put("vendorCanonicalUrl", target.Canonical);
                    }
                    else if (
                        rows.FirstOrDefault(r =>
                            r.Kind is ("asset" or "relatedAsset") && r.Subject == resolved
                        ) is
                        { } asset
                    )
                        app.Put(key + "Status", asset.Values.GetValueOrDefault("status"));
                }
            }
            AddAlternates(page, pages, normalizer, resolve);
            if (resolve != null)
            {
                if (!string.IsNullOrWhiteSpace(runDirectory) && (page.Document != null || page.Study.Count > 0))
                {
                    var stored = resolve(page.Url);
                    stored.Document = page.Document;
                    stored.Study = [.. page.Study];
                    stored.Http ??= page.Http;
                    stored.Navigation ??= page.Navigation;
                    PageSpillStore.Write(runDirectory, stored);
                }
                page.Document = null;
            }
        }
        foreach (
            var g in owners
                .Values.Where(r =>
                    r.Values.ContainsKey("brandId")
                    && r.Values.GetValueOrDefault("active") == "true"
                )
                .GroupBy(r => r.Values["brandId"])
        )
        foreach (var o in g.Where(o => pages.ContainsKey(o.Subject)))
        {
            var r = EvidenceRecord.At("location", o.Subject, "owner location inventory");
            r.Put(
                "verifiedLocationCount",
                g.Select(x => x.Values.GetValueOrDefault("locationId"))
                    .OfType<string>()
                    .Distinct()
                    .Count()
            );
            r.Put(
                "siblingUrls",
                string.Join(
                    " | ",
                    g.Where(x => x.Subject != o.Subject).Select(x => x.Subject).Take(8)
                )
            );
            pages[o.Subject].Study.Add(r);
        }
    }

    private static Dictionary<string, EvidenceRecord> OwnerRecords(string? file, UrlNormalizer urls)
    {
        var rows = new Dictionary<string, EvidenceRecord>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(file))
            return rows;
        if (new FileInfo(file).Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Owner location file exceeds 4 MiB.");
        using var data = JsonDocument.Parse(File.ReadAllBytes(file));
        foreach (var item in data.RootElement.EnumerateArray())
        {
            if (
                !item.TryGetProperty("url", out var url)
                || url.ValueKind != JsonValueKind.String
                || urls.Normalize(url.GetString()) is not { } u
                || !urls.IsInternal(u)
            )
                continue;
            var r = EvidenceRecord.At("owner", u, "owner location inventory");
            foreach (
                var k in new[]
                {
                    "locationId",
                    "brandId",
                    "active",
                    "name",
                    "countryCode",
                    "timezone",
                    "businessRecipient",
                }
            )
                if (
                    item.TryGetProperty(k, out var v)
                    && v.ValueKind
                        is JsonValueKind.String
                            or JsonValueKind.True
                            or JsonValueKind.False
                )
                    r.Put(
                        k,
                        v.ValueKind switch
                        {
                            JsonValueKind.True => "true",
                            JsonValueKind.False => "false",
                            _ => v.GetString(),
                        }
                    );
            if (!rows.TryAdd(u, r))
                throw new InvalidDataException(
                    "Duplicate normalized URL in owner location inventory: " + u
                );
        }
        return rows;
    }

    internal static void AddAlternates(
        SnapshotPage page,
        Dictionary<string, SnapshotPage> pages,
        UrlNormalizer normalizer,
        Func<string, PageSnapshot>? resolve = null
    )
    {
        foreach (
            var (rep, label) in new[]
            {
                (page.Document?.Raw, "raw HTML"),
                (page.Document?.Rendered, "rendered DOM"),
            }
        )
            if (rep != null)
                foreach (var alt in rep.Alternates)
                    Add(alt.Name, alt.Value, label, null, null);
        if (page.Http?.ResponseHeaders.TryGetValue("Link", out var headers) == true)
            foreach (var header in headers)
            foreach (Match entry in Regex.Matches(header, @"<([^>]+)>([^<>]*)"))
            {
                var attrs = entry.Groups[2].Value;
                string? Param(string name)
                {
                    var m = Regex.Match(
                        attrs,
                        "(?:^|;)\\s*" + name + "\\s*=\\s*(?:\"([^\"]*)\"|([^,;\\s]+))",
                        RegexOptions.IgnoreCase
                    );
                    return m.Success
                        ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                        : null;
                }
                if (
                    (Param("rel") ?? "")
                        .Split(' ')
                        .Contains("alternate", StringComparer.OrdinalIgnoreCase)
                    && Param("hreflang") is { } lang
                )
                    Add(lang, entry.Groups[1].Value, "HTTP Link", null, null);
            }
        foreach (var a in page.Study.Where(r => r.Kind == "sitemapAlternate").ToList())
            Add(
                a.Values.GetValueOrDefault("language") ?? "",
                a.Values.GetValueOrDefault("url") ?? "",
                "sitemap",
                a.Source,
                null
            );
        foreach (
            var a in page.Document?.Rendered?.Study.Where(r => r.Kind == "alternateAnchor") ?? []
        )
            Add(
                a.Values.GetValueOrDefault("language") ?? "",
                a.Values.GetValueOrDefault("url") ?? "",
                "rendered anchor",
                null,
                a.Values.GetValueOrDefault("text")
            );
        void Add(string lang, string href, string source, string? feed, string? text)
        {
            if (
                string.IsNullOrWhiteSpace(href)
                || normalizer.Normalize(href, new Uri(page.Url)) is not { } target
            )
                return;
            var r = EvidenceRecord.At("alternate", target, source);
            r.Put("source", source);
            r.Put("url", target);
            r.Put("language", lang);
            r.Put("feedUrl", feed);
            r.Put("anchorText", text);
            if (
                lang != "x-default"
                && Regex.IsMatch(lang, @"^[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*$")
            )
            {
                var parts = lang.Split('-');
                r.Put("parsedLanguage", parts[0].ToLowerInvariant());
                r.Put(
                    "parsedRegion",
                    parts
                        .Skip(1)
                        .FirstOrDefault(p =>
                            p.Length == 2 && p.All(char.IsAsciiLetter)
                            || p.Length == 3 && p.All(char.IsDigit)
                        )
                        ?.ToUpperInvariant()
                );
            }
            var a = Analysis.DomainNames.Registrable(new Uri(page.Url).IdnHost);
            var b = Analysis.DomainNames.Registrable(new Uri(target).IdnHost);
            if (a != null && b != null)
                r.Put("crossDomain", a != b);
            if (pages.TryGetValue(target, out var dest) && dest.StatusCode != 0)
            {
                r.Put("targetStatus", dest.StatusCode);
                var destDoc = dest.Document ?? resolve?.Invoke(target).Document;
                r.Put("targetLanguage", (destDoc?.Rendered ?? destDoc?.Raw)?.Language);
                if (dest.Canonical.Length > 0)
                    r.Put("targetCanonical", dest.Canonical == target);
            }
            page.Study.Add(r);
        }
    }
}
