namespace PageRank_Crawler.Crawling;

public sealed class UrlNormalizer
{
    private readonly HashSet<string> _ignoredParameters;
    private readonly HashSet<string> _hosts;
    private readonly int _port;
    private readonly bool _defaultPort;

    public UrlNormalizer(Uri site, IEnumerable<string>? ignoredParameters = null, IEnumerable<string>? hostAliases = null)
    {
        Site = site;
        _ignoredParameters = new HashSet<string>(ignoredParameters ?? [], StringComparer.OrdinalIgnoreCase);
        _hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { site.Host };
        foreach (var alias in hostAliases ?? [])
        {
            if (!string.IsNullOrWhiteSpace(alias))
                _hosts.Add(alias.Trim());
        }

        _port = site.Port;
        _defaultPort = site.IsDefaultPort;
    }

    public Uri Site { get; }

    public string? Normalize(string? href, Uri? baseUri = null)
    {
        if (string.IsNullOrWhiteSpace(href))
            return null;

        var basis = baseUri ?? Site;
        if (!Uri.TryCreate(basis, href.Trim(), out var uri))
            return null;

        if (uri.Scheme is not ("http" or "https"))
            return null;

        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.Host.ToLowerInvariant(),
            Port = uri.IsDefaultPort ? -1 : uri.Port,
            UserName = "",
            Password = "",
            Fragment = ""
        };

        // The trailing slash stays: /a and /a/ are different URLs to the server and to Google,
        // and stripping it turns a redirect from one to the other into a loop.
        builder.Path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
        builder.Query = BuildQuery(uri.Query);
        return builder.Uri.AbsoluteUri;
    }

    public bool IsInternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme is not ("http" or "https"))
            return false;

        if (!_hosts.Contains(uri.Host))
            return false;

        if (_defaultPort && uri.IsDefaultPort)
            return true;

        return uri.Port == _port;
    }

    public string Template(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => IsVariable(segment) ? "{id}" : segment);
        var path = "/" + string.Join('/', segments);
        if (path.Length > 1)
            path = path.TrimEnd('/');

        var keys = ParsePairs(uri.Query)
            .Select(pair => pair.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return keys.Count == 0 ? path : path + "?" + string.Join('&', keys);
    }

    private string BuildQuery(string query)
    {
        var pairs = ParsePairs(query)
            .Where(pair => !_ignoredParameters.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Value, StringComparer.Ordinal)
            .Select(pair => string.IsNullOrEmpty(pair.Value)
                ? Uri.EscapeDataString(pair.Key)
                : $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")
            .ToList();

        return pairs.Count == 0 ? "" : string.Join('&', pairs);
    }

    private static IEnumerable<(string Key, string Value)> ParsePairs(string query)
    {
        if (string.IsNullOrEmpty(query))
            yield break;

        var trimmed = query[0] == '?' ? query[1..] : query;
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split < 0)
            {
                yield return (Uri.UnescapeDataString(part), "");
                continue;
            }

            yield return (Uri.UnescapeDataString(part[..split]), Uri.UnescapeDataString(part[(split + 1)..]));
        }
    }

    private static bool IsVariable(string segment)
    {
        if (segment.Length == 0)
            return false;

        if (segment.All(char.IsDigit))
            return true;

        if (Guid.TryParse(segment, out _))
            return true;

        return segment.Length >= 8 && segment.All(char.IsAsciiHexDigit);
    }
}
