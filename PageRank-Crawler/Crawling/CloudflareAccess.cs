using PuppeteerSharp;

namespace PageRank_Crawler.Crawling;

/// <summary>One crawl, one HTTPS origin. Credentials never enter the serializable crawl config.</summary>
internal sealed class CloudflareAccess
{
    private const string Prefix = "PAGERANK_CF_ACCESS_";
    private readonly Uri _origin;
    private readonly Dictionary<string, string> _headers;
    private volatile bool _denied;

    private CloudflareAccess(Uri origin, Dictionary<string, string> headers)
    {
        _origin = origin;
        _headers = headers;
    }

    // Consume the credentials before starting Chrome or any metadata helpers. This is a
    // single-command CLI. Leaving these variables in the environment would expose them
    // to child processes, even when the browser visits a completely unrelated origin.
    internal static CloudflareAccess? FromEnvironment(Uri start) =>
        Read(start, Environment.GetEnvironmentVariable, name => Environment.SetEnvironmentVariable(name, null));

    internal static CloudflareAccess? Read(Uri start, Func<string, string?> get, Action<string> remove)
    {
        string? Take(string name)
        {
            var value = get(Prefix + name);
            if (value != null)
                remove(Prefix + name);
            return value;
        }

        var scope = Take("ORIGIN");
        var token = Take("TOKEN");
        var client = Take("CLIENT_ID");
        var secret = Take("CLIENT_SECRET");
        if (scope == null && token == null && client == null && secret == null)
            return null;

        if (!Uri.TryCreate(scope, UriKind.Absolute, out var origin) || !origin.IsWellFormedOriginalString()
            || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0
            || !IsBareOrigin(scope, origin)
            || !Matches(origin, start))
            throw new InvalidOperationException("Set PAGERANK_CF_ACCESS_ORIGIN to the exact HTTPS origin of the start URL.");

        static bool Valid(string? value) => !string.IsNullOrEmpty(value) && value.All(c => c is >= '!' and <= '~');
        if (Valid(token) && client == null && secret == null)
            return new(origin, new() { ["Cf-Access-Token"] = token! });
        if (token == null && Valid(client) && Valid(secret))
            return new(origin, new() { ["CF-Access-Client-Id"] = client!, ["CF-Access-Client-Secret"] = secret! });

        throw new InvalidOperationException(
            "Specify either PAGERANK_CF_ACCESS_TOKEN or both PAGERANK_CF_ACCESS_CLIENT_ID and PAGERANK_CF_ACCESS_CLIENT_SECRET.");
    }

    private static bool IsBareOrigin(string scope, Uri origin)
    {
        var authority = scope.EndsWith('/') ? scope[..^1] : scope;
        return authority.Equals(origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            || authority.Equals($"https://{origin.Host}:{origin.Port}", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Matches(Uri origin, Uri request) =>
        request.IsAbsoluteUri && request.Scheme == Uri.UriSchemeHttps && request.UserInfo.Length == 0
        && request.Port == origin.Port && request.IdnHost.Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase);

    // Fetch.continueRequest overrides apply to one hop only. Never use page-wide extra
    // headers, which would also authenticate third-party resources and redirects.
    internal Payload? BrowserOverrides(string url, IEnumerable<KeyValuePair<string, string>> original)
    {
        var allowed = Uri.TryCreate(url, UriKind.Absolute, out var uri) && Matches(_origin, uri);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var removed = false;
        foreach (var (key, value) in original)
        {
            if (key.Equals("Cf-Access-Token", StringComparison.OrdinalIgnoreCase)
                || key.Equals("CF-Access-Client-Id", StringComparison.OrdinalIgnoreCase)
                || key.Equals("CF-Access-Client-Secret", StringComparison.OrdinalIgnoreCase))
                removed = true;
            else
                headers[key] = value;
        }
        if (allowed)
            foreach (var (name, value) in _headers)
                headers[name] = value;
        return allowed || removed ? new Payload { Headers = headers } : null;
    }

    internal HttpMessageHandler Wrap(HttpMessageHandler inner) => new AccessHandler(this, inner);

    private sealed class AccessHandler(CloudflareAccess access, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            access.ThrowIfDenied();
            if (request.RequestUri is not { } uri || !Matches(access._origin, uri))
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            // Add after observation capture and remove before returning to the caller.
            foreach (var (name, value) in access._headers)
                request.Headers.Add(name, value);
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (access.Rejected((int)response.StatusCode, response.Headers.Location?.OriginalString))
                {
                    response.Dispose();
                    access.ThrowIfDenied();
                }
                return response;
            }
            finally
            {
                foreach (var name in access._headers.Keys)
                    request.Headers.Remove(name);
            }
        }
    }

    internal bool BrowserRejected(string url, int status, string? location) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && Matches(_origin, uri) && Rejected(status, location);

    private bool Rejected(int status, string? location)
    {
        if (status is 401 or 403 || status is >= 300 and < 400 && Uri.TryCreate(_origin, location, out var target)
            && (target.IdnHost.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase)
                || target.AbsolutePath.StartsWith("/cdn-cgi/access/", StringComparison.OrdinalIgnoreCase)))
            _denied = true;
        return _denied;
    }

    // Robots, sitemap and page collection recover from individual network failures.
    // Reject the whole report even when those handlers consumed the original error.
    internal void ThrowIfDenied()
    {
        if (_denied)
            throw new InvalidOperationException("Protected origin denied access. Check Cloudflare Access credentials and policy. Crawl stopped.");
    }
}
