using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

// Frame and loader IDs distinguish simultaneous loads of the same URL. A redirect response
// may share the final request's IDs, so only a successful document response can establish a commit.
internal sealed class BrowserFrameEvidence
{
    private readonly Dictionary<(string Frame, string Request), string> _loaders = [];
    private readonly HashSet<(string Frame, string Loader)> _commits = [];

    internal void Observe(string eventName, JsonElement data)
    {
        if (eventName == "Network.requestWillBeSent" && Field(data, "type") == "Document" &&
            Field(data, "requestId") is { } request && Field(data, "frameId") is { } frame && Field(data, "loaderId") is { } loader)
        {
            lock (_loaders)
                if (_loaders.Count < DocumentCollector.Limit) _loaders[(frame, request)] = loader;
        }
        else if (eventName == "Page.frameNavigated" && data.TryGetProperty("frame", out var nav) &&
            Field(nav, "unreachableUrl") is null && Field(nav, "id") is { } id && Field(nav, "loaderId") is { } committed)
        {
            lock (_loaders)
                if (_commits.Count < DocumentCollector.Limit) _commits.Add((id, committed));
        }
    }

    internal BrowserTransaction Resolve(BrowserTransaction response)
    {
        if (response.FrameId == null || response.RequestId == null || response.Kind != "Document") return response;
        lock (_loaders)
        {
            if (!_loaders.TryGetValue((response.FrameId, response.RequestId), out var loader)) return response;
            var committed = response.Status is >= 200 and < 300 and not (204 or 205) && _commits.Contains((response.FrameId, loader));
            return response with { LoaderId = loader, FrameCommitted = committed ? true : null };
        }
    }

    private static string? Field(JsonElement data, string key) => data.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s ? s : null;
}
