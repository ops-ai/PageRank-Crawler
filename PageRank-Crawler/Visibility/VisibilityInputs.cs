using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Visibility;

// Owner-supplied evidence and declared audit goals. No owner inputs are inferred from crawl traffic.
public sealed class VisibilityInputs
{
    public string Source { get; set; } = "";
    public DateTimeOffset? ObservedAt { get; set; }
    public DateTimeOffset? SearchAt { get; set; }
    public List<StoreInput> Stores { get; set; } = [];
    public List<ProfileInput> Profiles { get; set; } = [];
    public List<NoticeInput> Notices { get; set; } = [];
    public List<FinderInput> Finders { get; set; } = [];
    public List<AliasInput> Aliases { get; set; } = [];
    public List<SearchSlice> Search { get; set; } = [];
    public List<SerpInput> Results { get; set; } = [];
    public List<WatchInput> WatchPages { get; set; } = [];

    internal static VisibilityInputs Load(string? file, UrlNormalizer normalizer)
    {
        if (string.IsNullOrWhiteSpace(file))
            return new();
        using var stream = File.OpenRead(file);
        if (stream.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("Visibility input exceeds 16 MiB.");
        var input =
            JsonSerializer.Deserialize<VisibilityInputs>(
                stream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                    Converters = { new OffsetTimestampConverter() },
                }
            ) ?? throw new InvalidDataException("Expected a visibility input object.");
        if (string.IsNullOrWhiteSpace(input.Source) || input.ObservedAt == null)
            throw new InvalidDataException("Supply the roster source and observedAt.");
        foreach (var url in input.Targets())
            if (
                !Uri.TryCreate(url, UriKind.Absolute, out var u)
                || u.UserInfo.Length != 0
                || u.Fragment.Length != 0
                || normalizer.Normalize(url) != url
                || !normalizer.IsInternal(url)
            )
                throw new InvalidDataException(
                    "Visibility targets must be normalized internal URLs. Add brand aliases to Crawl:HostAliases."
                );
        if (
            input.Stores.Any(s => string.IsNullOrWhiteSpace(s.StoreId))
            || input.Stores.DistinctBy(s => s.StoreId).Count() != input.Stores.Count
            || input.Stores.DistinctBy(s => s.Url).Count() != input.Stores.Count
            || input
                .Stores.Where(s => s.ProfileId != null)
                .GroupBy(s => s.ProfileId)
                .Any(g => g.Count() > 1)
        )
            throw new InvalidDataException(
                "Store IDs, store URLs and assigned profile IDs must be unique."
            );
        foreach (var s in input.Stores)
        {
            if (
                s.Campaigns.Any(c => c.ValidThrough == default || string.IsNullOrWhiteSpace(c.Kind))
            )
                throw new InvalidDataException(
                    "Each campaign requires its kind and approved validThrough date."
                );
            if (s.ReopensOn <= s.ClosedFrom)
                throw new InvalidDataException("Reopening must follow the closure date.");
            if (s.TimeZone != null)
                _ = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone);
            if (
                s.Facts().Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 512)
                || s.Facts().Distinct().Count() > 64
            )
                throw new InvalidDataException(
                    "Use up to 64 nonempty public fact literals per store, each at most 512 characters."
                );
        }
        if (
            input.Profiles.Any(p => !p.Valid)
            || input.Notices.Any(n => !n.Valid)
            || input.Profiles.GroupBy(p => (p.StoreId, p.ProfileId, p.At)).Any(g => g.Count() > 1)
        )
            throw new InvalidDataException(
                "Profile observations need unique identity/time, source and valid review values; notices need dated, scoped evidence."
            );
        foreach (var finder in input.Finders)
            if (
                finder.Variants.Count > 8
                || finder.Variants.Any(v =>
                    !System.Text.RegularExpressions.Regex.IsMatch(
                        v.Language,
                        @"^[a-zA-Z]{2,8}(-[a-zA-Z0-9]{1,8})*$"
                    ) || !input.Stores.Any(s => s.StoreId == v.StoreId)
                )
            )
                throw new InvalidDataException(
                    "Finder variants require a supported language and known store ID (maximum eight per finder)."
                );
        bool WebUrl(string? s) =>
            Uri.TryCreate(s, UriKind.Absolute, out var u)
            && u.Scheme is "http" or "https"
            && u.UserInfo.Length == 0;
        if (
            input.Aliases.Any(a => !WebUrl(a.ExpectedUrl))
            || input.WatchPages.Any(w => !WebUrl(w.PlayerUrl))
            || input.Finders.GroupBy(f => f.Url).Any(g => g.Count() > 1)
            || input.Aliases.GroupBy(a => a.Url).Any(g => g.Count() > 1)
            || input.WatchPages.GroupBy(w => w.Url).Any(g => g.Count() > 1)
        )
            throw new InvalidDataException(
                "Finder, alias and watch URLs must each be unique. Supply absolute HTTP(S) expected destinations and players."
            );
        return input;
    }

    private sealed class OffsetTimestampConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(
            ref Utf8JsonReader reader,
            Type type,
            JsonSerializerOptions options
        )
        {
            var value = reader.GetString();
            if (
                value == null
                || !System.Text.RegularExpressions.Regex.IsMatch(value, @"(Z|[+-]\d{2}:\d{2})$")
                || !reader.TryGetDateTimeOffset(out var at)
            )
                throw new JsonException(
                    "Visibility timestamps require ISO 8601 with an explicit UTC offset."
                );
            return at;
        }

        public override void Write(
            Utf8JsonWriter writer,
            DateTimeOffset value,
            JsonSerializerOptions options
        ) => writer.WriteStringValue(value);
    }

    internal IEnumerable<string> Targets() =>
        Stores
            .Select(s => s.Url)
            .Concat(Finders.Select(f => f.Url))
            .Concat(Aliases.Select(a => a.Url))
            .Concat(WatchPages.Select(w => w.Url));
}

public sealed class HoursInput
{
    public Dictionary<string, string> Weekly { get; set; } = [];
    public Dictionary<string, string> Special { get; set; } = [];

    internal string? On(DateOnly day) =>
        Special.GetValueOrDefault(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        ?? Weekly.GetValueOrDefault(day.DayOfWeek.ToString());
}

public sealed class StoreInput
{
    public string StoreId { get; set; } = "";
    public string Url { get; set; } = "";
    public string? ProfileId { get; set; }
    public string? Name { get; set; }
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? Category { get; set; }
    public string? TimeZone { get; set; }
    public HoursInput Hours { get; set; } = new();
    public string? HoursText { get; set; }
    public List<string> Services { get; set; } = [];
    public DateOnly? ClosedFrom { get; set; }
    public DateOnly? ReopensOn { get; set; }
    public bool? ExpectedOpen { get; set; }
    public string? EntityId { get; set; }
    public bool? ExpectsStars { get; set; }
    public bool? ControlsReviews { get; set; }
    public List<DatedFact> Campaigns { get; set; } = [];

    internal IEnumerable<string> Facts() =>
        new[] { Address, HoursText }
            .OfType<string>()
            .Concat(Services)
            .Concat(Campaigns.Select(c => c.Literal));
}

public sealed record DatedFact(string Literal, DateOnly ValidThrough, string Kind);

public sealed class ProfileInput
{
    public string StoreId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string? AccountId { get; set; }
    public string? Status { get; set; }
    public string? DuplicateOf { get; set; }
    public string? Address { get; set; }
    public string? Category { get; set; }
    public string? Phone { get; set; }
    public string? LandingUrl { get; set; }
    public HoursInput Hours { get; set; } = new();
    public bool FieldsComplete { get; set; }
    public int? ReviewCount { get; set; }
    public decimal? Rating { get; set; }
    public string? ReviewCoverage { get; set; }
    internal bool Valid =>
        StoreId.Length > 0
        && ProfileId.Length > 0
        && Source.Length > 0
        && At != default
        && ReviewCount is not < 0
        && Rating is not (< 1 or > 5);
}

public sealed record NoticeInput(
    string Kind,
    string Subject,
    string Source,
    DateTimeOffset At,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string Detail
)
{
    internal bool Valid =>
        !string.IsNullOrWhiteSpace(Subject)
        && !string.IsNullOrWhiteSpace(Source)
        && !string.IsNullOrWhiteSpace(Detail)
        && At != default
        && Start != default
        && (End == null || End >= Start)
        && Kind is "review restriction" or "account suspension";
}

public sealed record FinderInput(string Url, List<VariantInput> Variants);

public sealed record VariantInput(string StoreId, string Language);

public sealed record AliasInput(string Url, string ExpectedUrl);

public sealed record WatchInput(
    string Url,
    string PlayerUrl,
    string? Decision,
    string? DecisionSource,
    DateTimeOffset? DecisionAt
);

public sealed record SearchSlice(
    string Page,
    string Query,
    string Device,
    string Country,
    DateOnly Start,
    DateOnly End,
    double Clicks,
    double Impressions,
    string Source
);

public sealed record SerpInput(
    string Query,
    string Device,
    string Country,
    DateTimeOffset At,
    string Source,
    List<string> Pages
);
