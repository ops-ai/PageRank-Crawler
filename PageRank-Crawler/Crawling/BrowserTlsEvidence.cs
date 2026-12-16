using System.Security.Cryptography;
using System.Text.Json;
using PuppeteerSharp;

namespace PageRank_Crawler.Crawling;

// The existing browser connection supplies this metadata. No second handshake or certificate override.
internal sealed class BrowserTlsEvidence
{
    private readonly Dictionary<string,string[]> _timestamps = new(StringComparer.Ordinal);

    internal void OnMessage(object? sender, MessageEventArgs args)
    {
        if (args.MessageID != "Network.responseReceived") return;
        var data = args.MessageData;
        if (!data.TryGetProperty("type", out var kind) || kind.GetString() != "Document" ||
            !data.TryGetProperty("response", out var response) || !response.TryGetProperty("url", out var url) ||
            !response.TryGetProperty("securityDetails", out var details) ||
            !details.TryGetProperty("signedCertificateTimestampList", out var timestamps) ||
            timestamps.ValueKind != JsonValueKind.Array || url.GetString() is not { } key) return;
        var ids = timestamps.EnumerateArray().Take(32)
            .Where(s => s.TryGetProperty("logId", out _))
            .Select(s => s.GetProperty("logId").GetString() ?? "").ToArray();
        lock (_timestamps)
            if (_timestamps.Count < 32) _timestamps[key] = ids;
    }

    internal string[]? Logs(string url)
    {
        lock (_timestamps) return _timestamps.GetValueOrDefault(url);
    }

    internal static async Task<string[]?> ChainAsync(IPage page, Uri origin)
    {
        var reply = await page.Client.SendAsync("Network.getCertificate", new { origin = origin.GetLeftPart(UriPartial.Authority) });
        if (reply is not { } json || !json.TryGetProperty("tableNames", out var chain) || chain.ValueKind != JsonValueKind.Array)
            return null;
        return chain.EnumerateArray().Take(16)
            .Select(cert => Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(cert.GetString()!)))).ToArray();
    }
}
