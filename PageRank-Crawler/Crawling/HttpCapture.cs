using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

internal static class HttpCapture
{
    internal static readonly HttpRequestOptionsKey<HttpObservation> ObservationKey = new("CrawlHttpObservation");

    internal static ValueTask<Stream> ObserveConnection(SocketsHttpPlaintextStreamFilterContext context, CancellationToken token)
    {
        if (context.PlaintextStream is SslStream tls && context.InitialRequestMessage.Options.TryGetValue(ObservationKey, out var capture))
        {
            capture.TlsProtocol = tls.SslProtocol.ToString();
            capture.Alpn = tls.NegotiatedApplicationProtocol.Protocol.IsEmpty ? null : tls.NegotiatedApplicationProtocol.ToString();
            try
            {
                capture.CipherSuite = tls.NegotiatedCipherSuite.ToString();
                capture.CipherSuiteCode = (int)tls.NegotiatedCipherSuite;
            }
            catch (PlatformNotSupportedException) { /* Optional runtime metadata. */ }
            capture.PeerCertificateSha256 = tls.RemoteCertificate?.GetCertHashString(HashAlgorithmName.SHA256);
        }
        return ValueTask.FromResult(context.PlaintextStream);
    }

    private static readonly HashSet<string> HeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "User-Agent",
        "Accept",
        "Accept-Encoding",
        "If-Modified-Since",
        "If-None-Match",
        "Content-Type",
        "Content-Encoding",
        "Content-Length",
        "Content-Range",
        "Content-Disposition",
        "Content-Language",
        "Location",
        "Cache-Control",
        "ETag",
        "Last-Modified",
        "Refresh",
        "X-Robots-Tag",
        "Strict-Transport-Security",
        "X-Frame-Options",
        "Content-Security-Policy",
        "Link",
    };

    internal static string? FrameAncestors(string? policy) => policy?.Split(';').Select(p => p.Trim())
        .FirstOrDefault(p => p.StartsWith("frame-ancestors ", StringComparison.OrdinalIgnoreCase));

    internal static Dictionary<string, string[]> Headers(params HttpHeaders[] sources)
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var headers in sources)
        {
            foreach (var (key, values) in headers.NonValidated)
            {
                if (key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
                    result[key] = values.Select(FrameAncestors).OfType<string>().Take(16).ToArray();
                else if (HeaderNames.Contains(key))
                    result[key] = values.Take(16).Select(EvidencePrivacy.StripUserInfo).Select(value => value[..Math.Min(value.Length, 2048)]).ToArray();
            }
        }
        return result;
    }

    private static async Task<MemoryStream> ReadBoundedAsync(Stream input, int limit, CancellationToken token)
    {
        var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (output.Length <= limit)
        {
            var size = (int)Math.Min(buffer.Length, limit + 1 - output.Length);
            var read = await input.ReadAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            if (read == 0) break;
            output.Write(buffer, 0, read);
        }
        return output;
    }

    private sealed class DecoderStack : IDisposable
    {
        private readonly Stack<Stream> _owned = [];
        internal Stream Output { get; private set; }
        internal bool Supported { get; private set; } = true;

        internal DecoderStack(Stream source, IEnumerable<string> encodings)
        {
            Output = source;
            foreach (var name in encodings.Reverse())
            {
                if (name.Equals("identity", StringComparison.OrdinalIgnoreCase)) continue;
                Stream? layer = name.ToLowerInvariant() switch
                {
                    "gzip" => new GZipStream(Output, CompressionMode.Decompress, true),
                    "deflate" => new ZLibStream(Output, CompressionMode.Decompress, true),
                    "br" => new BrotliStream(Output, CompressionMode.Decompress, true),
                    _ => null
                };
                if (layer == null) { Supported = false; break; }
                _owned.Push(layer);
                Output = layer;
            }
        }

        public void Dispose()
        {
            foreach (var layer in _owned) layer.Dispose();
        }
    }

    // Keep the existing two-million-character limit and cap bytes independently for non-text responses.
    internal static async Task<string> ReadBodyAsync(HttpContent content, HttpObservation observation, CancellationToken token)
    {
        const int maxBytes = 8_000_000;
        const int maxChars = 2_000_000;
        await using var wire = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var encoded = await ReadBoundedAsync(wire, maxBytes, token).ConfigureAwait(false);
        observation.EncodedBytesRead = (int)Math.Min(encoded.Length, maxBytes);
        var wireComplete = encoded.Length <= maxBytes;
        if (wireComplete)
            observation.EncodedSha256 = Convert.ToHexString(SHA256.HashData(encoded.GetBuffer().AsSpan(0, (int)encoded.Length)));
        if (!wireComplete) encoded.SetLength(maxBytes);
        encoded.Position = 0;
        using var decoders = new DecoderStack(encoded, content.Headers.ContentEncoding);
        if (!decoders.Supported) return "";
        var input = decoders.Output;
        using var bytes = await ReadBoundedAsync(input, maxBytes, token).ConfigureAwait(false);
        var truncated = !wireComplete || bytes.Length > maxBytes;
        if (bytes.Length > maxBytes) bytes.SetLength(maxBytes);
        observation.DecodedBytesRead = (int)bytes.Length;
        observation.BodyTruncated = truncated;
        if (!truncated)
            observation.BodySha256 = Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        bytes.Position = 0;
        var encoding = Encoding.UTF8;
        if (observation.Charset is { Length: > 0 } charset)
        {
            try { encoding = Encoding.GetEncoding(charset.Trim('"')); }
            catch (ArgumentException) { /* Unknown charset; retain declaration and use UTF-8/BOM fallback. */ }
        }
        using var reader = new StreamReader(bytes, encoding, detectEncodingFromByteOrderMarks: true);
        var chars = new char[Math.Min(maxChars, (int)bytes.Length)];
        var length = await reader.ReadBlockAsync(chars.AsMemory(), token).ConfigureAwait(false);
        observation.TextTruncated = truncated || reader.Peek() != -1;
        return new string(chars, 0, length);
    }
}
