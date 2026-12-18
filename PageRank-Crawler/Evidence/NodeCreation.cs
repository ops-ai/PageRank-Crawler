using System.Text.Json;
using PuppeteerSharp;

namespace PageRank_Crawler.Evidence;

internal static class NodeCreation
{
    internal static async Task EnableAsync(ICDPSession session)
    {
        try
        {
            await session.SendAsync("DOM.enable");
            await session.SendAsync("DOM.setNodeStackTracesEnabled", new { enable = true });
        }
        catch (PuppeteerException)
        { /* Experimental domain is optional across Chrome versions. */
        }
    }

    internal static async Task<List<EvidenceRecord>> ReadAsync(ICDPSession session)
    {
        List<EvidenceRecord> rows = [];
        try
        {
            var doc = await session.SendAsync<JsonElement>("DOM.getDocument", new { depth = 0 });
            var root = doc.GetProperty("root").GetProperty("nodeId").GetInt32();
            var result = await session.SendAsync<JsonElement>(
                "DOM.querySelectorAll",
                new
                {
                    nodeId = root,
                    selector = "h1,h2,h3,p,a,img,video,audio,iframe,main,article,section,div[role],button,object,embed",
                }
            );
            foreach (var id in result.GetProperty("nodeIds").EnumerateArray().Take(24))
            {
                var stack = await session.SendAsync<JsonElement>(
                    "DOM.getNodeStackTraces",
                    new { nodeId = id.GetInt32() }
                );
                if (
                    !stack.TryGetProperty("creation", out var creation)
                    || !creation.TryGetProperty("callFrames", out var frames)
                )
                    continue;
                foreach (var f in frames.EnumerateArray())
                {
                    if (
                        !f.TryGetProperty("url", out var url)
                        || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var script)
                        || script.Scheme is not ("http" or "https")
                    )
                        continue;
                    var r = EvidenceRecord.At(
                        "node",
                        "cdp-node-" + id.GetInt32(),
                        "Chrome DOM node creation stack"
                    );
                    r.Put("creationScript", script.AbsoluteUri);
                    rows.Add(r);
                    break;
                }
            }
        }
        catch (PuppeteerException)
        { /* Document navigated or the domain was unavailable. */
        }
        return rows;
    }
}
