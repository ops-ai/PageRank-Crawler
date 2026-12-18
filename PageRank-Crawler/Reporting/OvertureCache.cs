using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PageRank_Crawler.Reporting;

// Only S3 listing results can supply an object name. No site parameters or coordinates leave the machine.
internal static class OvertureCache
{
    private const string Bucket = "https://overturemaps-us-west-2.s3.us-west-2.amazonaws.com/";
    private const int MaxListingBytes = 1024 * 1024;
    private const long MaxReleaseBytes = 2L * 1024 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        MaxResponseContentBufferSize = MaxListingBytes,
        Timeout = TimeSpan.FromMinutes(2)
    };

    internal sealed record Part(string Name, long Size);
    internal sealed record Release(string Version, Part[] Parts)
    {
        internal DateOnly Date => DateOnly.ParseExact(Version[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        internal string Prefix => $"release/{Version}/theme=divisions/type=division/";
        internal string PathFor(string root, Part part) => Path.Combine(root, Version, part.Name);
    }

    private static bool ValidVersion(string? version) => version is { Length: >= 12 and <= 16 }
        && version[10] == '.' && version[11..].All(char.IsAsciiDigit)
        && DateOnly.TryParseExact(version[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool Valid(Release? release) =>
        release is { Parts.Length: > 0 and <= 64 } && ValidVersion(release.Version)
        && release.Parts.All(p => p is { Size: >= 12 and <= MaxReleaseBytes, Name.Length: <= 180 }
            && Regex.IsMatch(p.Name, @"\Apart-[a-zA-Z0-9._-]+\.parquet\z"))
        && release.Parts.Sum(p => p.Size) <= MaxReleaseBytes
        && release.Parts.DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Count() == release.Parts.Length;

    private static Release? ReadCache(string root, FileInfo manifest)
    {
        if (!manifest.Exists || manifest.Length > MaxListingBytes) return null;
        try
        {
            var release = JsonSerializer.Deserialize<Release>(File.ReadAllText(manifest.FullName));
            return Valid(release) && release!.Parts.All(p => Present(release.PathFor(root, p), p.Size)) ? release : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Present(string path, long size)
    {
        if (!File.Exists(path)) return false;
        using var file = File.OpenRead(path);
        if (file.Length != size) return false;
        Span<byte> magic = stackalloc byte[4];
        file.ReadExactly(magic);
        if (!magic.SequenceEqual("PAR1"u8)) return false;
        file.Seek(-4, SeekOrigin.End);
        file.ReadExactly(magic);
        return magic.SequenceEqual("PAR1"u8);
    }

    internal static async Task<(Release Data, string Status)> Get(string root, bool refresh, CancellationToken token,
        HttpClient? client = null)
    {
        client ??= Client;
        token.ThrowIfCancellationRequested();
        var manifest = new FileInfo(Path.Combine(root, "latest.json"));
        var cached = ReadCache(root, manifest);
        if (cached != null && !refresh && DateTime.UtcNow - manifest.LastWriteTimeUtc < TimeSpan.FromDays(7))
            return (cached, "cached");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        try
        {
            var release = await Latest(client, timeout.Token).ConfigureAwait(false);
            Directory.CreateDirectory(Path.Combine(root, release.Version));
            foreach (var part in release.Parts)
            {
                var path = release.PathFor(root, part);
                if (Present(path, part.Size)) continue;
                await Download(client, release.Prefix + part.Name, path, part.Size, timeout.Token).ConfigureAwait(false);
            }

            // Publish the manifest only after all parts have arrived, preserving the previous cache on failure.
            var tmp = manifest.FullName + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(release), timeout.Token).ConfigureAwait(false);
                File.Move(tmp, manifest.FullName, true);
            }
            finally { File.Delete(tmp); }
            return (release, "checked latest release");
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is HttpRequestException or IOException or XmlException or InvalidDataException or OperationCanceledException)
        {
            if (cached != null) return (cached, $"refresh failed ({e.GetType().Name}), using previously cached release");
            if (e is OperationCanceledException) throw new TimeoutException("Overture download timed out.", e);
            throw;
        }
    }

    private static async Task<XElement> List(HttpClient client, string query, CancellationToken token)
    {
        var xml = await client.GetStringAsync(Bucket + "?list-type=2&" + query, token).ConfigureAwait(false);
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxListingBytes
        });
        var root = XElement.Load(reader);
        if (root.Name.LocalName != "ListBucketResult" || root.Element(root.Name.Namespace + "IsTruncated")?.Value != "false")
            throw new InvalidDataException("Incomplete Overture listing.");
        return root;
    }

    private static async Task<Release> Latest(HttpClient client, CancellationToken token)
    {
        var root = await List(client, "prefix=release/&delimiter=/", token).ConfigureAwait(false);
        var ns = root.Name.Namespace;
        var version = root.Elements(ns + "CommonPrefixes").Select(p => (string?)p.Element(ns + "Prefix"))
            .Where(p => p != null && p.StartsWith("release/", StringComparison.Ordinal) && p.EndsWith('/'))
            .Select(p => p!["release/".Length..].TrimEnd('/')).Where(ValidVersion)
            .OrderByDescending(v => v[..10], StringComparer.Ordinal)
            .ThenByDescending(v => int.Parse(v[11..], CultureInfo.InvariantCulture)).FirstOrDefault()
            ?? throw new InvalidDataException("No Overture releases available.");
        var release = new Release(version, []);
        var files = await List(client, "prefix=" + release.Prefix, token).ConfigureAwait(false);
        var parts = files.Elements(ns + "Contents")
            .Where(e => ((string?)e.Element(ns + "Key"))?.EndsWith(".parquet", StringComparison.Ordinal) == true)
            .Select(e =>
            {
                var key = e.Element(ns + "Key")!.Value;
                if (!key.StartsWith(release.Prefix, StringComparison.Ordinal)
                    || !long.TryParse((string?)e.Element(ns + "Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                    throw new InvalidDataException("Invalid Overture object.");
                return new Part(key[release.Prefix.Length..], size);
            }).ToArray();
        release = release with { Parts = parts };
        return Valid(release) ? release : throw new InvalidDataException("Invalid or oversized Overture division release.");
    }

    private static async Task Download(HttpClient client, string key, string path, long size, CancellationToken token)
    {
        using var response = await client.GetAsync(Bucket + key, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != size)
            throw new InvalidDataException("Overture size changed.");

        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    if (output.Position + count > size) throw new InvalidDataException("Oversized Overture download.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
                if (output.Position != size) throw new InvalidDataException("Incomplete Overture download.");
            }
            if (!Present(tmp, size)) throw new InvalidDataException("Invalid Overture Parquet file.");
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
}
