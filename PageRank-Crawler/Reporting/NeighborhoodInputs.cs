using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Evidence;

namespace PageRank_Crawler.Reporting;

internal sealed record NeighborhoodArea(string Id, string City, string Region, string Country, string Name,
    double Latitude, double Longitude, string Source, DateOnly AsOf)
{
    [JsonIgnore] public bool Imported { get; init; }
    [JsonIgnore] public bool Manual { get; init; }
    [JsonIgnore] public bool Selected { get; init; }
    public bool CoordinateConflict { get; init; }
}

internal sealed record InventoryStore(string LocationId, string BrandId, string Url, string Address,
    bool Active, DateTimeOffset ObservedAt, string Source);

internal sealed record LocalEvidence(string AreaId, string Source, DateOnly AsOf, string Difference, string ParentUrl);

internal sealed record NeighborhoodInputs
{
    internal SearchInputs Search { get; init; } = new();
    internal double RadiusMiles { get; init; } = 5;
    internal int LocationCount { get; init; } = 3;
    internal string DiscoveryNote { get; init; } = "";
    internal LocationMode Mode { get; init; } = LocationMode.Neighborhoods;
    internal IReadOnlyList<NeighborhoodArea> Areas { get; init; } = [];
    internal IReadOnlyList<InventoryStore> Stores { get; init; } = [];
    internal IReadOnlyList<LocalEvidence> LocalEvidence { get; init; } = [];

    internal sealed class Inventory
    {
        public required int Version { get; init; }
        public List<NeighborhoodArea> Areas { get; init; } = [];
        public List<NeighborhoodArea> Manual { get; init; } = [];
        public List<string> Selected { get; init; } = [];
        public List<string> Excluded { get; init; } = [];
        public List<InventoryStore> Stores { get; init; } = [];
        public List<LocalEvidence> LocalEvidence { get; init; } = [];
    }

    internal static NeighborhoodInputs Load(string? path, LocationMode mode = LocationMode.Neighborhoods,
        IReadOnlyList<NeighborhoodArea>? discovered = null, bool rosterOnly = false)
    {
        if (mode != LocationMode.Neighborhoods) return new() { Mode = mode };
        var file = Read(path);
        var points = discovered ?? [];
        return Merge(file, points, rosterOnly);
    }

    internal static Inventory Read(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new Inventory { Version = 1 };
        using var stream = File.OpenRead(path);
        try
        {
            return JsonSerializer.Deserialize<Inventory>(stream, new JsonSerializerOptions
            {
                Converters = { new OffsetTimestamp() },
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                RespectRequiredConstructorParameters = true,
                RespectNullableAnnotations = true,
                AllowDuplicateProperties = false,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            }) ?? throw new InvalidDataException("Expected a neighborhood inventory object.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Invalid neighborhood file {path} at {e.Path}: {e.Message}", e);
        }
    }

    internal static NeighborhoodInputs Merge(Inventory file, IReadOnlyList<NeighborhoodArea> points, bool rosterOnly = false)
    {
        Require(file.Version == 1, "version must be 1");
        var byId = new Dictionary<string, NeighborhoodArea>();
        var places = new Dictionary<(string, string, string, string), List<NeighborhoodArea>>();
        // Local points take precedence. Resolve aliases before applying selection, exclusions and evidence.
        var supplied = file.Areas.Select(a => Mark(a, false)).Concat(file.Manual.Select(a => Mark(a, true))).ToArray();
        var overrides = supplied.Select(Key).ToHashSet();
        foreach (var area in supplied.Concat(points.Select(p => Mark(p, false))))
        {
            var field = $"area {area.Id}";
            Text(area.Id, "area id");
            Text(area.Name, field + " name");
            Text(area.Country, field + " country");
            Text(area.Region, field + " region");
            Text(area.City, field + " city");
            Text(area.Source, field + " source");
            Require(area.AsOf != default, field + " asOf is required");
            Require(area.Latitude >= -90 && area.Latitude <= 90, field + " latitude must be -90 to 90");
            Require(area.Longitude >= -180 && area.Longitude <= 180, field + " longitude must be -180 to 180");
            Require(byId.TryAdd(area.Id, area) || Key(byId[area.Id]) == Key(area), field + " has conflicting markets or names");
            if (!places.TryGetValue(Key(area), out var matches)) places.Add(Key(area), matches = []);
            matches.Add(area);
        }

        var excluded = new HashSet<string>();
        if (!rosterOnly)
            foreach (var id in file.Excluded)
            {
                Text(id, "excluded id");
                excluded.Add(id);
            }
        var selected = new HashSet<string>();
        if (!rosterOnly)
            foreach (var id in file.Selected)
            {
                Require(id != null && byId.ContainsKey(id), $"selected contains unknown area id {id}");
                selected.Add(id!);
            }
        var areas = places.Values.Select(group =>
        {
            var first = group[0];
            if (group.Any(a => excluded.Contains(a.Id)))
            {
                Require(!group.Any(a => selected.Contains(a.Id)), $"{first.Id} is both selected and excluded");
                return null;
            }
            var primary = overrides.Contains(Key(first)) ? group.Where(supplied.Contains) : group;
            return first with
            {
                Source = group.Count == 1 ? first.Source : string.Join(" | ", group.Select(a =>
                    FormattableString.Invariant($"{a.Id} {a.Source} ({a.AsOf:yyyy-MM-dd}, {a.Latitude}, {a.Longitude})")).Distinct()),
                Selected = group.Any(a => selected.Contains(a.Id)),
                Manual = group.Any(a => a.Manual),
                CoordinateConflict = primary.Any(a => a.CoordinateConflict || (a.Latitude, a.Longitude) != (first.Latitude, first.Longitude))
            };
        }).OfType<NeighborhoodArea>().ToList();

        var ids = new HashSet<string>();
        var urls = new HashSet<string>();
        foreach (var store in file.Stores)
        {
            if (store == null) throw new InvalidDataException("stores contains a null record.");
            var field = $"store {store.LocationId}";
            Text(store.LocationId, "store locationId");
            Text(store.BrandId, field + " brandId");
            Text(store.Address, field + " address");
            Text(store.Source, field + " source");
            Require(store.ObservedAt != default, field + " observedAt is required");
            Require(SafeUrl(store.Url), field + " url must be an absolute HTTP(S) URL without credentials or fragments");
            Require(ids.Add(store.LocationId) && urls.Add(store.Url), field + " has a duplicate locationId or url");
        }

        if (rosterOnly) return new() { Stores = file.Stores };
        var evidence = new Dictionary<string, LocalEvidence>();
        foreach (var item in file.LocalEvidence)
        {
            if (item == null || !byId.TryGetValue(item.AreaId, out var area))
                throw new InvalidDataException("localEvidence requires a known areaId.");
            var id = places[Key(area)][0].Id;
            var field = $"localEvidence {id}";
            Require(areas.Any(a => a.Id == id), field + " refers to an excluded area");
            Text(item.Source, field + " source");
            Text(item.Difference, field + " difference");
            Require(item.AsOf != default, field + " asOf is required");
            Require(SafeUrl(item.ParentUrl), field + " parentUrl must be an absolute HTTP(S) URL without credentials or fragments");
            Require(evidence.TryAdd(id, item with { AreaId = id }), field + " has a duplicate areaId");
        }
        return new() { Areas = areas, Stores = file.Stores, LocalEvidence = evidence.Values.ToArray() };
    }

    private sealed class OffsetTimestamp : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var at)
                && reader.GetString() is [.., 'Z'] or [.., '+' or '-', _, _, ':', _, _]) return at;
            throw new JsonException("observedAt requires ISO 8601 with an explicit UTC offset.");
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private static NeighborhoodArea Mark(NeighborhoodArea? area, bool manual) =>
        area == null ? throw new InvalidDataException("areas or manual contains a null record.")
            : area with { Manual = manual, Imported = !manual };

    private static (string, string, string, string) Key(NeighborhoodArea a) =>
        (Normalize(a.Country), Normalize(a.Region), Normalize(a.City), Normalize(a.Name));

    internal static string Normalize(string value) => string.Join(' ',
        value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static void Text(string value, string field) => Require(!string.IsNullOrWhiteSpace(value), field + " is required");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message + ".");
    }

    private static bool SafeUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http" && uri.UserInfo == "" && uri.Fragment == ""
        && uri.IsWellFormedOriginalString() && uri.AbsoluteUri == url && EvidenceRecord.Clean(url) == url;

    internal static bool Internal(RunSnapshot run, string url) =>
        SafeUrl(url) && Uri.TryCreate(run.StartUrl.Length > 0 ? run.StartUrl : "https://" + run.Host, UriKind.Absolute, out var site)
        && new UrlNormalizer(site).IsInternal(url);

    internal void ValidateTargets(RunSnapshot run)
    {
        foreach (var item in LocalEvidence)
            Require(Internal(run, item.ParentUrl), $"localEvidence {item.AreaId} parentUrl must be internal to the snapshot host");
        foreach (var store in Stores)
            Require(Internal(run, store.Url), $"store {store.LocationId} url must be internal to the snapshot host");
    }
}
