using System.Text.Json;
using System.Text.RegularExpressions;

namespace PageRank_Crawler.Evidence;

// Samples stay grouped by CDP request ID so equal URLs in different frames do not share a status.
internal sealed partial class BrowserEvents(bool textEnabled)
{
    private readonly List<EvidenceRecord> _events = [];
    private readonly Dictionary<string, EvidenceRecord> _requests = [];
    private bool _capped;
    private readonly object _gate = new();

    [GeneratedRegex(
        @"(?i)\b(?:authorization\s*:\s*(?:bearer|basic)\s+\S+|bearer\s+\S+|(?:password|api[_-]?key|token|cookie|authorization)\s*[:=]\s*\S+)",
        RegexOptions.NonBacktracking
    )]
    private static partial Regex Secrets();

    private static string? V(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var x) ? x.ToString() : null;

    private static JsonElement Obj(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var x) ? x : default;

    internal void Observe(string name, JsonElement e)
    {
        lock (_gate)
        {
            var id = V(e, "requestId");
            if (name == "Network.requestWillBeSent" && id != null)
            {
                if (_requests.Count >= 96 && !_requests.ContainsKey(id))
                {
                    _capped = true;
                    return;
                }
                var request = Obj(e, "request");
                var url = V(request, "url");
                if (url == null || !IsWeb(url))
                    return;
                if (
                    _requests.TryGetValue(id, out var previous)
                    && Obj(e, "redirectResponse").ValueKind == JsonValueKind.Object
                )
                {
                    previous.Put("redirectTarget", url);
                    previous.Put("status", V(Obj(e, "redirectResponse"), "status"));
                    Emit(previous);
                }
                var r = EvidenceRecord.At("request", id, "Chrome Network");
                r.Put("url", url);
                r.Put("method", V(request, "method"));
                r.Put("kind", V(e, "type"));
                r.Put("frameId", V(e, "frameId"));
                r.Put("wallTime", V(e, "wallTime"));
                var stack = Obj(Obj(e, "initiator"), "stack");
                AddStack(stack, id);
                _requests[id] = r;
            }
            else if (id != null && _requests.TryGetValue(id, out var req))
            {
                if (name == "Network.responseReceived")
                {
                    var resp = Obj(e, "response");
                    req.Put("finalUrl", V(resp, "url"));
                    req.Put("status", V(resp, "status"));
                    req.Put("mime", V(resp, "mimeType"));
                    req.Put("cached", V(resp, "fromDiskCache"));
                    var headers = Obj(resp, "headers");
                    if (headers.ValueKind == JsonValueKind.Object)
                        foreach (var h in headers.EnumerateObject())
                        {
                            var k = h.Name.ToLowerInvariant();
                            if (
                                k
                                is "content-type"
                                    or "content-length"
                                    or "cache-control"
                                    or "last-modified"
                                    or "etag"
                            )
                                req.Put("header." + k, h.Value.ToString());
                        }
                }
                else if (
                    name == "Network.dataReceived"
                    && long.TryParse(V(e, "dataLength"), out var bytes)
                )
                {
                    long.TryParse(req.Values.GetValueOrDefault("bodyBytes"), out var oldBytes);
                    req.Put("bodyBytes", oldBytes + bytes);
                }
                else if (name == "Network.loadingFailed")
                {
                    req.Put("state", "failed");
                    req.Put("canceled", V(e, "canceled"));
                    req.Put("corsError", V(Obj(e, "corsErrorStatus"), "corsError"));
                }
                else if (name == "Network.loadingFinished")
                {
                    req.Put("state", "finished");
                    req.Put("transferBytes", V(e, "encodedDataLength"));
                }
            }
            else if (name == "Runtime.consoleAPICalled" || name == "Runtime.exceptionThrown")
            {
                var exception = name == "Runtime.exceptionThrown";
                var d = exception ? Obj(e, "exceptionDetails") : e;
                var r = EvidenceRecord.At(
                    exception ? "exception" : "console",
                    V(e, "timestamp") ?? "",
                    name
                );
                r.Put("level", exception ? "exception" : V(e, "type"));
                r.Put("timestamp", V(e, "timestamp"));
                r.Put("url", V(d, "url"));
                r.Put("line", V(d, "lineNumber"));
                var stack = Obj(d, "stackTrace");
                var frames = Obj(stack, "callFrames");
                if (frames.ValueKind == JsonValueKind.Array && frames.GetArrayLength() > 0)
                {
                    var f = frames[0];
                    r.Put("url", V(f, "url"));
                    r.Put("line", V(f, "lineNumber"));
                }
                if (textEnabled)
                {
                    string? message = V(d, "text");
                    if (!exception && Obj(e, "args") is { ValueKind: JsonValueKind.Array } args)
                        message = string.Join(
                            " ",
                            args.EnumerateArray()
                                .Take(3)
                                .Where(a =>
                                    Obj(a, "value").ValueKind
                                        is JsonValueKind.String
                                            or JsonValueKind.Number
                                            or JsonValueKind.True
                                            or JsonValueKind.False
                                )
                                .Select(a => V(a, "value"))
                                .Where(v => v != null)
                        );
                    if (message != null)
                        r.Put("message", Secrets().Replace(message, "[redacted]"));
                }
                Emit(r);
                AddStack(stack, r.Subject);
            }
            else if (name is "Page.javascriptDialogOpening" or "Page.windowOpen")
            {
                var dialog = name.EndsWith("DialogOpening", StringComparison.Ordinal);
                var r = EvidenceRecord.At(dialog ? "dialog" : "popup", V(e, "url") ?? "", name);
                r.Put("url", V(e, "url"));
                r.Put("type", V(e, "type"));
                if (dialog && textEnabled && V(e, "message") is { } msg)
                    r.Put("message", Secrets().Replace(msg, "[redacted]"));
                r.Put("name", V(e, "windowName"));
                r.Put("features", V(e, "windowFeatures"));
                Emit(r);
            }
        }
    }

    private static bool IsWeb(string u) =>
        Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    internal void Opened(string url)
    {
        lock (_gate)
        {
            var r = EvidenceRecord.At("popup", url, "Chrome popup target created");
            r.Put("url", url);
            r.Put("allowed", true);
            Emit(r);
        }
    }

    private void Emit(EvidenceRecord r)
    {
        if (_events.Count < 96)
            _events.Add(r);
        else
            _capped = true;
    }

    private void AddStack(JsonElement stack, string subject)
    {
        if (Obj(stack, "callFrames") is not { ValueKind: JsonValueKind.Array } frames)
            return;
        foreach (var f in frames.EnumerateArray().Take(3))
        {
            var r = EvidenceRecord.At("stack", subject, "Chrome call frame");
            r.Put("url", V(f, "url"));
            r.Put("function", V(f, "functionName"));
            r.Put("line", V(f, "lineNumber"));
            r.Put("column", V(f, "columnNumber"));
            Emit(r);
        }
    }

    internal List<EvidenceRecord> Snapshot()
    {
        lock (_gate)
        {
            var coverage = EvidenceRecord.At("browserCapture", "session", "Chrome event limits");
            coverage.Put("capped", _capped);
            return
            [
                coverage,
                .. _events,
                .. _requests.Values.Select(r => new EvidenceRecord
                {
                    Kind = r.Kind,
                    Subject = r.Subject,
                    Source = r.Source,
                    Values = new(r.Values),
                }),
            ];
        }
    }
}
