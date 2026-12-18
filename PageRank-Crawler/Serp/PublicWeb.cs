using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace PageRank_Crawler.Serp;

internal static class PublicWeb
{
    // Discard tracking-only queries. Never send or persist arbitrary parameters, credentials or fragments.
    internal static string? Clean(string? value)
    {
        if (value is not { Length: > 0 and <= 2048 } || value.Contains('\\') || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") ||
            !u.IsDefaultPort || u.UserInfo.Length != 0 || u.HostNameType != UriHostNameType.Dns ||
            !u.IdnHost.Contains('.') || u.IdnHost.EndsWith('.') || u.IdnHost.Split('.')[^1] is
                "local" or "localhost" or "internal" or "home" or "lan" or "onion") return null;
        if (u.Query.Length > 0 && u.Query[1..].Split('&').Any(p =>
            !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("gclid=", StringComparison.OrdinalIgnoreCase)))
            return null;
        return u.GetLeftPart(UriPartial.Path);
    }

    private static readonly IPNetwork[] Reserved = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
        "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4",
        "168.63.129.16/32"
    }.Select(IPNetwork.Parse).ToArray();

    internal static bool Public(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && !Reserved.Any(n => n.Contains(address));

    internal static HttpClient Client() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ActivityHeadersPropagator = null,
        MaxResponseHeadersLength = 32,
        PooledConnectionLifetime = TimeSpan.Zero,
        SslOptions = { CertificateChainPolicy = new X509ChainPolicy
        {
            DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck
        } },
        ConnectCallback = async (context, token) =>
        {
            var endpoint = context.DnsEndPoint;
            var ips = await Dns.GetHostAddressesAsync(endpoint.Host + ".", AddressFamily.InterNetwork, token);
            if (ips.Length == 0 || !ips.All(Public)) throw new HttpRequestException("No public IPv4 route.");
            // Connect to the checked address directly. TLS and Host still use the original name.
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(ips[0], endpoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 4_000_000 };
}
