using System.Text;
using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Serp;

internal sealed record Landing(string Final, DateTimeOffset CheckedUtc, string Status, Facts? Facts = null);

internal sealed class LandingFetcher(HttpClient http, TimeSpan? interval = null)
{
    private const string Agent = "PageRankCrawler";
    private readonly Dictionary<string, RobotsPolicy?> _robots = [];
    private DateTimeOffset _next;

    internal async Task Fetch(string start, OrganicRun run, Action save, CancellationToken token)
    {
        var hops = new List<string>();
        var url = start;
        Landing result;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (hops.Contains(url)) { result = Failure("Redirect loop"); break; }
            if (run.Pages.TryGetValue(url, out var previous)) { result = previous; break; }
            if (PublicWeb.Clean(url) != url) { result = Failure("Unsafe URL"); break; }
            hops.Add(url);
            run.Pages[url] = Failure("Interrupted");
            save();
            try
            {
                var uri = new Uri(url);
                var origin = uri.GetLeftPart(UriPartial.Authority);
                if (!_robots.TryGetValue(origin, out var policy))
                    _robots[origin] = policy = await Robots(uri, token);
                if (policy == null) { result = Failure("Robots unavailable"); break; }
                if (!policy.IsAllowed(uri)) { result = Failure("Blocked by robots"); break; }

                var response = await Read(uri, false, token);
                if (response.Code is 301 or 302 or 303 or 307 or 308)
                {
                    if (hops.Count > 3) { result = Failure("Redirect limit"); break; }
                    if (response.Location == null || !Uri.TryCreate(uri, response.Location, out var next) ||
                        PublicWeb.Clean(next.AbsoluteUri) is not { } clean ||
                        Comparison.Site(clean) != Comparison.Site(start) ||
                        (uri.Scheme == "https" && next.Scheme != "https") || Comparison.Excluded(run.Plan, clean) != null)
                    {
                        result = Failure("Unsafe or out-of-scope redirect");
                        break;
                    }
                    url = clean;
                    continue;
                }
                if (response.Body == null) { result = Failure($"HTTP {response.Code} or unsupported content"); break; }
                var page = PageExtractor.FromHtml(response.Body, uri);
                if (Regex.IsMatch(page.Title + " " + page.H1, @"\b(404|page not found|access denied|just a moment|attention required|security check|service unavailable)\b",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                    Regex.IsMatch(page.VisibleText, @"\b(verify you are human|checking your browser|enable javascript and cookies to continue)\b",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    result = Failure("Possible challenge or error page");
                    break;
                }
                var facts = Facts.Extract(page, uri, run.Plan);
                result = new Landing(url, DateTimeOffset.UtcNow, facts.Words < 10 ? "Limited HTML" : "HTML", facts);
                break;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                result = Failure("Network, size, timeout or parse failure");
                break;
            }
        }
        foreach (var hop in hops) run.Pages[hop] = result;
        save();
        Landing Failure(string status) => new(url, DateTimeOffset.UtcNow, status);
    }

    private async Task<RobotsPolicy?> Robots(Uri uri, CancellationToken token)
    {
        try
        {
            var response = await Read(new Uri(uri, "/robots.txt"), true, token);
            if (response.Code is 404 or 410) return RobotsPolicy.AllowAll;
            if (response.Body == null || response.Body.Contains('\0')) return null;
            // Normalize percent-encoded unreserved bytes and non-ASCII rule paths to the
            // same escaped representation as Uri.PathAndQuery before matching.
            var rules = Regex.Replace(response.Body, @"%[0-9A-Fa-f]{2}|[^\x00-\x7F]+", m =>
            {
                if (m.Value[0] != '%') return Uri.EscapeDataString(m.Value);
                var c = (char)Convert.ToByte(m.Value[1..], 16);
                return char.IsAsciiLetterOrDigit(c) || "-._~".Contains(c) ? c.ToString() : m.Value.ToUpperInvariant();
            });
            return RobotsPolicy.Parse(rules, Agent);
        }
        catch (Exception) when (!token.IsCancellationRequested) { return null; }
    }

    private async Task<(int Code, Uri? Location, string? Body)> Read(Uri uri, bool robots, CancellationToken token)
    {
        var delay = _next - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
        _next = DateTimeOffset.UtcNow + (interval ?? TimeSpan.FromSeconds(1));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(Agent + "/1.0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        var code = (int)response.StatusCode;
        var mime = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (code != 200 || (robots ? mime is not ("text/plain" or null) : mime is not ("text/html" or "application/xhtml+xml")))
            return (code, response.Headers.Location, null);
        await response.Content.LoadIntoBufferAsync(robots ? 512_000 : 2_000_000, limit.Token);
        var bytes = await response.Content.ReadAsByteArrayAsync(limit.Token);
        return (code, null, new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'));
    }
}
