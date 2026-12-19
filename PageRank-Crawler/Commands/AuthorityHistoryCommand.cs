using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Commands;

internal static class AuthorityHistoryCommand
{
    private sealed record Manifest(int Version, AuthorityPair[] Pairs);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        WriteIndented = true,
        NewLine = "\n"
    };

    private static readonly JsonSerializerOptions SnapshotJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        Converters = { new DatedTimestamp() }
    };

    // A scheduler may run in another time zone. Never infer a local offset for saved timestamps.
    private sealed class DatedTimestamp : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var text = reader.GetString();
            if (text == null || !reader.TryGetDateTimeOffset(out var value) ||
                !(text.EndsWith('Z') || text.Length >= 6 && text[^6] is '+' or '-'
                    && text[^3] == ':'))
                throw new JsonException("Snapshot timestamps require an explicit UTC offset.");
            return value;
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }

    internal static void Run(string[] args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (args is not [var manifest, var destination] ||
            !Path.GetExtension(destination).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use authority-history manifest.json history.json.");

        var output = Path.GetFullPath(destination);
        using var lease = File.Open(output + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (new FileInfo(output).LinkTarget != null)
            throw new IOException("Use a regular history file.");
        var plan = Load(manifest);
        var directory = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var prior = File.Exists(output) ? File.ReadAllBytes(output) : null;
        var existing = prior == null ? 0 : CountPairs(prior);
        if (existing > plan.Pairs.Length)
            throw new InvalidDataException("Keep all existing pairs in the manifest.");

        var history = new AuthorityHistory();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        for (var i = 0; i < plan.Pairs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            Append(history, directory, plan.Pairs[i], today, token);
            if (i + 1 != existing) continue;

            // Reproduce every byte, including the provenance and computed results. Never trust
            // a count, model label or checksum read from an existing file in isolation.
            if (!history.Serialize(Json).AsSpan().SequenceEqual(prior))
                throw new InvalidDataException("History differs from replay. Restore original inputs or use a new history path.");
        }

        token.ThrowIfCancellationRequested();
        if (existing < plan.Pairs.Length)
            Publish(output, prior, history.Serialize(Json), token);
        Console.WriteLine($"Authority v1: {plan.Pairs.Length} pairs, {plan.Pairs.Length - existing} added.");
    }

    private static Manifest Load(string path)
    {
        using var file = File.OpenRead(path);
        var plan = JsonSerializer.Deserialize<Manifest>(file, Json);
        if (plan is not { Version: 1, Pairs.Length: > 0 })
            throw new InvalidDataException("Supply a version 1 manifest with one or more pairs.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        static bool Invalid(string value) => string.IsNullOrWhiteSpace(value) || value.Trim() != value || value.Any(char.IsControl);
        foreach (var pair in plan.Pairs)
            if (pair == null || Invalid(pair.Id) || !ids.Add(pair.Id) || pair.Environment != null && Invalid(pair.Environment)
                || Invalid(pair.Snapshot) || Invalid(pair.Observations))
                throw new InvalidDataException("Each pair needs a unique id, snapshot and observations path and valid environment.");
        return plan;
    }

    private static int CountPairs(byte[] prior)
    {
        using var document = JsonDocument.Parse(prior);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("pairs", out var pairs) ||
            pairs.ValueKind != JsonValueKind.Array || pairs.GetArrayLength() == 0)
            throw new InvalidDataException("Destination is not an authority history.");
        return pairs.GetArrayLength();
    }

    private static void Append(AuthorityHistory history, string directory, AuthorityPair pair,
        DateOnly today, CancellationToken token)
    {
        // Parse and hash the same bytes, even if an input path is replaced during replay.
        var snapshot = File.ReadAllBytes(Path.GetFullPath(pair.Snapshot, directory));
        var observations = File.ReadAllBytes(Path.GetFullPath(pair.Observations, directory));
        using var later = new MemoryStream(observations, writable: false);
        var offset = snapshot.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
        using var document = JsonDocument.Parse(snapshot.AsMemory(offset), new JsonDocumentOptions
        {
            AllowDuplicateProperties = false
        });
        var root = document.RootElement;
        // RunSnapshot defaults missing arrays to empty. That would silently turn a
        // partial export into a graph with no edges or no eligible pages.
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array || !root.TryGetProperty("links", out var links)
            || links.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Snapshot {pair.Id} must include pages and links arrays.");
        var saved = root.TryGetProperty("graphEnvironment", out var label) ? label.GetString() : null;
        if (saved != null && (string.IsNullOrWhiteSpace(saved) || saved.Trim() != saved || saved.Any(char.IsControl)
            || pair.Environment != null && pair.Environment != saved))
            throw new InvalidDataException($"Invalid or inconsistent graph environment for {pair.Id}.");
        var environment = saved ?? pair.Environment ?? "default";
        var run = root.Deserialize<RunSnapshot>(SnapshotJson)
            ?? throw new InvalidDataException($"Missing snapshot in {pair.Id}.");
        history.Append(pair, environment, run, Convert.ToHexString(SHA256.HashData(snapshot)),
            AuthorityCalibration.Load(later), Convert.ToHexString(SHA256.HashData(observations)), today, token);
    }

    private static void Publish(string path, byte[]? prior, byte[] bytes, CancellationToken token)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (prior != null && !File.ReadAllBytes(path).AsSpan().SequenceEqual(prior))
                throw new IOException("History changed during replay.");
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: prior != null);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
