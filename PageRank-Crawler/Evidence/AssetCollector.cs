using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Evidence;

internal static class AssetCollector
{
    internal const int Limit = 2 * 1024 * 1024;

    private sealed record Reference(
        string Url,
        string Kind,
        string? Original = null,
        string? Language = null
    );

    internal static async Task CollectAsync(
        HttpClient http,
        IRobotsPolicy robots,
        Uri page,
        DocumentCapture document,
        string userAgent,
        CancellationToken token
    )
    {
        var doc = document.Rendered ?? document.Raw;
        if (doc == null)
            return;
        var existing = doc
            .Study.Concat(
                document.Rendered != null
                    ? document.Raw?.Study.Where(r => r.Kind.StartsWith("schema.")) ?? []
                    : []
            )
            .ToArray();
        var basis = Uri.TryCreate(doc.BaseUri, UriKind.Absolute, out var docBase) ? docBase : page;
        IEnumerable<Reference> VideoReferences()
        {
            foreach (
                var video in existing.Where(r =>
                    r.Kind == "schema.VideoObject" && r.Values.ContainsKey("contentUrl")
                )
            )
            {
                var url = video.Values["contentUrl"];
                if (
                    video.Values.GetValueOrDefault("relation")
                    is not ("trailer" or "videoPreview" or "preview")
                )
                {
                    yield return new(url, "media");
                    continue;
                }
                var original = existing.FirstOrDefault(r =>
                    r.Kind == "schema.VideoObject"
                    && r.Subject == video.Values.GetValueOrDefault("parent")
                    && r.Source.Split(' ')[0] == video.Source.Split(' ')[0]
                );
                if (
                    original?.Values.GetValueOrDefault("contentUrl") is { } primary
                    && Uri.TryCreate(basis, primary, out var origin)
                    && origin.Scheme is ("http" or "https")
                    && Uri.TryCreate(basis, url, out var candidate)
                    && origin != candidate
                )
                    yield return new(url, "preview", origin.AbsoluteUri);
            }
        }
        var refs = existing
            .Where(r =>
                r.Kind == "track"
                && r.Values.GetValueOrDefault("kind") is ("captions" or "subtitles")
                && r.Values.GetValueOrDefault("mediaKind") == "video"
                && existing.Any(m =>
                    m.Kind == "media"
                    && m.Values.GetValueOrDefault("kind") == "video"
                    && m.Subject == r.Values.GetValueOrDefault("media")
                )
            )
            .Select(r => new Reference(
                r.Subject,
                "track",
                r.Values.GetValueOrDefault("media"),
                r.Values.GetValueOrDefault("language")
            ))
            .Concat(
                existing
                    .Where(r =>
                        r.Kind.StartsWith("schema.") && r.Values.ContainsKey("thumbnailUrl")
                    )
                    .Select(r => new Reference(
                        r.Values["thumbnailUrl"],
                        "thumbnail",
                        r.Values.GetValueOrDefault("contentUrl")
                            ?? r.Values.GetValueOrDefault("url")
                    ))
            )
            .Concat(
                existing
                    .Where(r => r.Kind == "media" && r.Values.ContainsKey("poster"))
                    .Select(r => new Reference(r.Values["poster"], "thumbnail", r.Subject))
            )
            .Concat(VideoReferences())
            .Concat(
                existing
                    .Where(r => r.Kind == "schema.Product" && r.Values.ContainsKey("image"))
                    .SelectMany(r =>
                        r.Values["image"].Split(" | ", StringSplitOptions.RemoveEmptyEntries)
                    )
                    .Select(u => new Reference(u, "image"))
            )
            .Concat(
                existing
                    .Where(r =>
                        r.Kind == "schema.ImageObject" && r.Values.ContainsKey("contentUrl")
                    )
                    .Select(r => new Reference(r.Values["contentUrl"], "image"))
            )
            .Concat(
                existing
                    .Where(r => r.Kind == "media")
                    .Select(r => new Reference(r.Subject, "media"))
            )
            .Concat(doc.ImageOccurrences.Select(i => new Reference(i.Url, "image")))
            .Distinct()
            .ToArray();
        var remaining = 12;
        foreach (var reference in refs)
        {
            if (remaining == 0)
                break;
            if (
                !Uri.TryCreate(basis, reference.Url, out var url)
                || url.UserInfo.Length != 0
                || url.GetLeftPart(UriPartial.Authority) != page.GetLeftPart(UriPartial.Authority)
                || !robots.IsAllowed(url)
                || url.Scheme is not ("http" or "https")
                || reference.Url.Contains("[redacted]", StringComparison.Ordinal)
            )
                continue;
            remaining--;
            var a = EvidenceRecord.At(
                reference.Kind == "image" ? "asset" : "relatedAsset",
                url.AbsoluteUri,
                "opt-in same-origin asset GET"
            );
            a.Put("url", url.AbsoluteUri);
            a.Put("filename", Path.GetFileName(url.LocalPath));
            a.Put("role", reference.Kind);
            doc.Study.Add(a);
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                var timeout = http.Timeout;
                deadline.CancelAfter(
                    timeout > TimeSpan.Zero && timeout < TimeSpan.FromSeconds(15)
                        ? timeout
                        : TimeSpan.FromSeconds(15)
                );
                var readToken = deadline.Token;
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                req.Headers.AcceptEncoding.ParseAdd("identity");
                using var resp = await http.SendAsync(
                    req,
                    HttpCompletionOption.ResponseHeadersRead,
                    readToken
                );
                a.Put("status", (int)resp.StatusCode);
                a.Put("mime", resp.Content.Headers.ContentType?.MediaType);
                a.Put("declaredBytes", resp.Content.Headers.ContentLength);
                if (
                    !resp.IsSuccessStatusCode
                    || resp.StatusCode == HttpStatusCode.PartialContent
                    || resp.Content.Headers.ContentEncoding.Any(v => v != "identity")
                )
                {
                    a.Put("state", "incomplete response");
                    continue;
                }
                using var b = new MemoryStream();
                await using var input = await resp.Content.ReadAsStreamAsync(readToken);
                var buf = new byte[16384];
                while (b.Length <= Limit)
                {
                    var n = await input.ReadAsync(
                        buf.AsMemory(0, (int)Math.Min(buf.Length, Limit + 1 - b.Length)),
                        readToken
                    );
                    if (n == 0)
                        break;
                    b.Write(buf, 0, n);
                }
                a.Put("bytesRead", b.Length);
                if (b.Length > Limit)
                {
                    a.Put("state", "capped");
                    continue;
                }
                a.Put("state", "complete");
                a.Put("completeBytes", b.Length);
                var bytes = b.ToArray();
                a.Put("sha256", Convert.ToHexString(SHA256.HashData(bytes)));
                if (reference.Kind == "track")
                {
                    doc.Study.AddRange(
                        Captions(bytes, url.AbsoluteUri, reference.Language, reference.Original)
                    );
                    continue;
                }
                if (reference.Kind is "media" or "preview")
                {
                    var streams = await MediaStreams.ProbeAsync(bytes, url.AbsoluteUri, token);
                    doc.Study.AddRange(streams);
                    if (
                        reference.Kind == "preview"
                        && bytes.Length > 0
                        && (
                            a.Values.GetValueOrDefault("mime")
                                ?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true
                            || streams.Any(s => s.Values.GetValueOrDefault("kind") == "video")
                        )
                    )
                    {
                        var preview = EvidenceRecord.At(
                            "preview",
                            url.AbsoluteUri,
                            "publisher-declared preview asset"
                        );
                        preview.Put("original", reference.Original);
                        preview.Put("mime", a.Values.GetValueOrDefault("mime"));
                        preview.Put("bytes", bytes.Length);
                        var video = streams.FirstOrDefault(r =>
                            r.Values.GetValueOrDefault("kind") == "video"
                        );
                        foreach (var key in new[] { "durationSec", "width", "height" })
                            preview.Put(key, video?.Values.GetValueOrDefault(key));
                        doc.Study.Add(preview);
                    }
                    continue;
                }
                if (bytes.Length > 0)
                    try
                    {
                        doc.Study.AddRange(MediaMetadata.Decode(bytes, url.AbsoluteUri, a));
                    }
                    catch (MetadataExtractor.ImageProcessingException)
                    {
                        a.Put("metadataState", "unsupported or invalid image metadata");
                    }
                if (reference.Kind == "thumbnail")
                {
                    var t = EvidenceRecord.At(
                        "thumbnail",
                        url.AbsoluteUri,
                        "declared thumbnail/poster"
                    );
                    var originalUrl =
                        reference.Original != null
                        && Uri.TryCreate(basis, reference.Original, out var resolved)
                            ? resolved.AbsoluteUri
                            : null;
                    t.Put("original", originalUrl);
                    foreach (var key in new[] { "width", "height", "mime", "completeBytes" })
                        t.Put(
                            key == "completeBytes" ? "bytes" : key,
                            a.Values.GetValueOrDefault(key)
                        );
                    var original = existing.FirstOrDefault(r =>
                        r.Kind is "image" or "media" && r.Subject == originalUrl
                    );
                    t.Put("originalHeight", original?.Values.GetValueOrDefault("height"));
                    t.Put("originalWidth", original?.Values.GetValueOrDefault("width"));
                    doc.Study.Add(t);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                a.Put("state", "timeout");
            }
            catch (Exception ex)
                when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                a.Put("metadataState", ex.GetType().Name);
            }
        }
    }

    internal static List<EvidenceRecord> Captions(
        byte[] bytes,
        string source,
        string? language,
        string? media
    )
    {
        var result = new List<EvidenceRecord>();
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n");
        int offset = 0;
        foreach (var block in Regex.Split(text, @"\n[ \t]*\n").Take(258))
        {
            var lines = block.Split('\n');
            var i = Array.FindIndex(lines, s => s.Contains("-->", StringComparison.Ordinal));
            if (i < 0 || i + 1 >= lines.Length)
                continue;
            var m = Regex.Match(
                lines[i],
                @"^((?:\d+:)?\d{2}:\d{2}[.,]\d{3})\s+-->\s+((?:\d+:)?\d{2}:\d{2}[.,]\d{3})(?:\s|$)"
            );
            if (
                !m.Success
                || !ParseTime(m.Groups[1].Value, out var start)
                || !ParseTime(m.Groups[2].Value, out var end)
                || end < start
            )
                continue;
            var cue = WebUtility
                .HtmlDecode(Regex.Replace(string.Join(' ', lines.Skip(i + 1)), "<[^>]{1,128}>", ""))
                .Trim();
            var r = EvidenceRecord.At("cue", media ?? source, source);
            r.Put("source", source);
            r.Put("language", language);
            r.Put("text", cue);
            r.Put("charOffset", offset);
            r.Put("startSec", start.TotalSeconds);
            r.Put("endSec", end.TotalSeconds);
            r.Put("startMs", start.TotalMilliseconds);
            r.Put("endMs", end.TotalMilliseconds);
            if (language != null)
                r.Put("wordCount", Analysis.TextTokens.Tokenize(cue).Count);
            result.Add(r);
            offset += cue.Length + 1;
        }
        return result;
        static bool ParseTime(string s, out TimeSpan t) =>
            TimeSpan.TryParseExact(
                s.Replace(',', '.'),
                [@"mm\:ss\.fff", @"hh\:mm\:ss\.fff"],
                CultureInfo.InvariantCulture,
                out t
            );
    }
}
