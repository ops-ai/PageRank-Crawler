using System.Net;
using PageRank_Crawler.Models;
using Microsoft.Extensions.Logging;

namespace PageRank_Crawler.Crawling;

public interface IRobotsPolicy
{
    bool IsAllowed(Uri uri);

    IReadOnlyList<string> Sitemaps { get; }
}

public sealed class RobotsPolicy : IRobotsPolicy
{
    private readonly IReadOnlyList<Rule> _rules;

    private RobotsPolicy(IReadOnlyList<Rule> rules, IReadOnlyList<string> sitemaps)
    {
        _rules = rules;
        Sitemaps = sitemaps;
    }

    public IReadOnlyList<string> Sitemaps { get; }

    private RobotsPolicy? _imagePolicy;
    private string _loadState = "parsed";
    private string _agent = "*";
    internal RobotsDecision? Explain(Uri target)
    {
        if (SourceUrl == null || RetrievedAt == null || target.GetLeftPart(UriPartial.Authority) != new Uri(SourceUrl).GetLeftPart(UriPartial.Authority))
            return null;
        var rule = Winner(target);
        return new(SourceUrl, RetrievedAt.Value, _loadState, _agent, rule == null ? null : (rule.Allow ? "Allow: " : "Disallow: ") + rule.Pattern,
            _loadState == "retrieval failed" ? null : rule?.Allow ?? true);
    }
    internal ResourceRule? ImageRule(string url)
    {
        if (_imagePolicy == null || SourceUrl == null || !Uri.TryCreate(url, UriKind.Absolute, out var image) ||
            image.GetLeftPart(UriPartial.Authority) != new Uri(SourceUrl).GetLeftPart(UriPartial.Authority)) return null;
        return new(url, "Googlebot-Image", _imagePolicy.IsAllowed(image), SourceUrl, RetrievedAt);
    }

    public string? SourceUrl { get; private set; }
    public DateTimeOffset? RetrievedAt { get; private set; }

    public static RobotsPolicy AllowAll { get; } = new([], []);

    public static RobotsPolicy Parse(string text, string userAgentToken = "Googlebot")
    {
        var groups = new List<Group>();
        Group? current = null;
        var sitemaps = new List<string>();

        foreach (var rawLine in text.Split('\n'))
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;

            var colon = line.IndexOf(':');
            if (colon < 0)
                continue;

            var field = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (field.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (current == null || current.Rules.Count > 0)
                {
                    current = new Group();
                    groups.Add(current);
                }

                current.Agents.Add(value);
            }
            else if (field.Equals("allow", StringComparison.OrdinalIgnoreCase) && current != null && value.Length > 0)
            {
                current.Rules.Add(new Rule(true, value));
            }
            else if (field.Equals("disallow", StringComparison.OrdinalIgnoreCase) && current != null && value.Length > 0)
            {
                current.Rules.Add(new Rule(false, value));
            }
            else if (field.Equals("sitemap", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            {
                sitemaps.Add(value);
            }
        }

        var selected = SelectGroup(groups, userAgentToken);
        return new RobotsPolicy(selected?.Rules ?? [], sitemaps) { _agent = selected?.Agents.FirstOrDefault(a => a.Equals(userAgentToken, StringComparison.OrdinalIgnoreCase)) ?? "*" };
    }

    public static async Task<IRobotsPolicy> LoadAsync(HttpClient http, Uri site, string userAgent, ILogger logger, CancellationToken cancellationToken)
    {
        var robotsUri = new Uri(site, "/robots.txt");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, robotsUri);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new RobotsPolicy([], []) { SourceUrl = robotsUri.AbsoluteUri, RetrievedAt = DateTimeOffset.UtcNow, _loadState = "HTTP 404" };

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("robots.txt returned {Status}; allowing all URLs", (int)response.StatusCode);
                return new RobotsPolicy([], []) { SourceUrl = robotsUri.AbsoluteUri, RetrievedAt = DateTimeOffset.UtcNow, _loadState = "retrieval failed" };
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var policy = Parse(text);
            policy._imagePolicy = Parse(text, "Googlebot-Image");
            policy.SourceUrl = robotsUri.AbsoluteUri;
            policy.RetrievedAt = DateTimeOffset.UtcNow;
            logger.LogInformation("Loaded robots.txt with {Rules} rules and {Sitemaps} sitemaps", policy._rules.Count, policy.Sitemaps.Count);
            return policy;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read robots.txt; allowing all URLs");
            return new RobotsPolicy([], []) { SourceUrl = robotsUri.AbsoluteUri, RetrievedAt = DateTimeOffset.UtcNow, _loadState = "retrieval failed" };
        }
    }

    public bool IsAllowed(Uri uri) => Winner(uri)?.Allow ?? true;

    private Rule? Winner(Uri uri)
    {
        var path = uri.PathAndQuery;
        Rule? winner = null;
        foreach (var rule in _rules)
        {
            if (!rule.Matches(path))
                continue;

            if (winner == null
                || rule.Pattern.Length > winner.Pattern.Length
                || (rule.Pattern.Length == winner.Pattern.Length && rule.Allow && !winner.Allow))
            {
                winner = rule;
            }
        }

        return winner;
    }

    private static Group? SelectGroup(IReadOnlyList<Group> groups, string token)
    {
        Group? specific = null;
        Group? wildcard = null;
        foreach (var group in groups)
        {
            foreach (var agent in group.Agents)
            {
                if (agent == "*")
                    wildcard ??= group;
                else if (agent.Equals(token, StringComparison.OrdinalIgnoreCase)
                    && (specific == null || agent.Length > specific.Agents.Max(a => a.Length)))
                    specific = group;
            }
        }

        return specific ?? wildcard;
    }

    private static string StripComment(string line)
    {
        var hash = line.IndexOf('#');
        return hash < 0 ? line : line[..hash];
    }

    private sealed class Group
    {
        public List<string> Agents { get; } = [];

        public List<Rule> Rules { get; } = [];
    }

    private sealed class Rule
    {
        public Rule(bool allow, string pattern)
        {
            Allow = allow;
            Pattern = pattern;
        }

        public bool Allow { get; }

        public string Pattern { get; }

        public bool Matches(string path) => Wildcard(Pattern, path);

        private static bool Wildcard(string pattern, string value)
        {
            var anchored = pattern.EndsWith('$');
            if (anchored)
                pattern = pattern[..^1];

            return Match(pattern, 0, value, 0, anchored);
        }

        private static bool Match(string pattern, int patternIndex, string value, int valueIndex, bool anchored)
        {
            while (patternIndex < pattern.Length)
            {
                if (pattern[patternIndex] == '*')
                {
                    if (patternIndex == pattern.Length - 1)
                        return true;

                    for (var skip = valueIndex; skip <= value.Length; skip++)
                    {
                        if (Match(pattern, patternIndex + 1, value, skip, anchored))
                            return true;
                    }

                    return false;
                }

                if (valueIndex >= value.Length || pattern[patternIndex] != value[valueIndex])
                    return false;

                patternIndex++;
                valueIndex++;
            }

            return !anchored || valueIndex == value.Length;
        }
    }
}
