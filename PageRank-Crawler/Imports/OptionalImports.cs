using System.Globalization;
using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Imports;

public sealed class ImportFiles
{
    public string? Crux { get; set; }
    public string? Rdap { get; set; }
    public string? Merchant { get; set; }
}

public sealed class ImportEvidence
{
    public string Version { get; set; } = "EWC-126 revision 2 / optional imports v1";
    public string? CruxFile { get; set; }
    public string? RdapFile { get; set; }
    public string? MerchantFile { get; set; }
    public List<CruxObservation> Crux { get; set; } = [];
    public List<RegistrationObservation> Registrations { get; set; } = [];
    public List<MerchantObservation> Offers { get; set; } = [];
}

public sealed record CruxObservation(
    string Page,
    string Subject,
    string Scope,
    string FormFactor,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    decimal? ClsP75,
    int? InpP75Ms,
    int? LcpP75Ms
);

public sealed record RegistrationObservation(
    string Domain,
    string RegistryUrl,
    DateTimeOffset RetrievedAt,
    string? EventAction,
    DateTimeOffset? EventDate,
    int? RegistryAgeDays,
    int? LastCreationDaysSince1995,
    string Coverage
);

public sealed record MerchantObservation(
    string AccountId,
    string ItemId,
    string Country,
    string Language,
    string LandingUrl,
    string Coverage,
    string? FeedTitle,
    string? PageTitle,
    bool? TitleMatches,
    string? FeedDescription,
    string? PageDescription,
    bool? DescriptionMatches
);

internal static class OptionalImports
{
    internal static void Apply(RunSnapshot run, ImportFiles files)
    {
        var result = new ImportEvidence();
        if (!string.IsNullOrWhiteSpace(files.Crux))
        {
            using var data = ReadJson(files.Crux);
            result.Crux = CruxImport.Read(Records(data), run.Pages);
            result.CruxFile = Path.GetFileName(files.Crux);
        }
        if (!string.IsNullOrWhiteSpace(files.Rdap))
        {
            using var data = ReadJson(files.Rdap);
            result.Registrations = RdapImport.Read(Records(data), run);
            result.RdapFile = Path.GetFileName(files.Rdap);
        }
        if (!string.IsNullOrWhiteSpace(files.Merchant))
        {
            using var input = Open(files.Merchant);
            result.Offers = MerchantImport.Read(input, run.Pages, run.EvidenceDirectory);
            result.MerchantFile = Path.GetFileName(files.Merchant);
        }
        run.OptionalImports = result;
    }

    private static IEnumerable<JsonElement> Records(JsonDocument data) =>
        data.RootElement.ValueKind switch
        {
            JsonValueKind.Array => data.RootElement.EnumerateArray(),
            JsonValueKind.Object => [data.RootElement],
            _ => throw new InvalidDataException(
                "Expected a JSON object or array of import records."
            ),
        };

    private static JsonDocument ReadJson(string path)
    {
        using var stream = Open(path);
        return JsonDocument.Parse(stream);
    }

    private static FileStream Open(string path)
    {
        var stream = File.OpenRead(path);
        if (stream.Length <= 32 * 1024 * 1024)
            return stream;
        stream.Dispose();
        throw new InvalidDataException($"Import exceeds 32 MiB: {Path.GetFileName(path)}");
    }

    internal static JsonElement Property(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v)
            ? v
            : default;

    internal static string? Text(this JsonElement element, string name) =>
        element.Property(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    internal static Uri? WebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u)
        && u.Scheme is ("http" or "https")
        && u.UserInfo.Length == 0
            ? u
            : null;

    internal static string UrlKey(Uri url) =>
        url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);

    internal static bool Timestamp(string? text, out DateTimeOffset value)
    {
        value = default;
        return text is { Length: >= 20 }
            && text.Contains('T')
            && (
                text.EndsWith('Z')
                || (text.Length >= 6 && text[^6] is ('+' or '-') && text[^3] == ':')
            )
            && DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out value
            );
    }
}
