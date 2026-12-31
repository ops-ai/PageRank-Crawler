using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Imports;

internal static partial class MerchantImport
{
    private sealed record Offer(
        string Account,
        string Item,
        string Country,
        string Language,
        string Url,
        string? Title,
        string? Description
    );

    [GeneratedRegex(@"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    [GeneratedRegex(@"\s+", RegexOptions.NonBacktracking)]
    private static partial Regex Whitespace();

    internal static List<MerchantObservation> Read(Stream input, IEnumerable<SnapshotPage> pages, string? evidenceDirectory = null)
    {
        using var csv = new TextFieldParser(input, Encoding.UTF8, true, true)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        csv.SetDelimiters(",");
        var headers =
            csv.ReadFields() ?? throw new InvalidDataException("Merchant CSV requires a header.");
        var columns = headers
            .Select((name, i) => (name: name.Trim(), i))
            .ToDictionary(x => x.name, x => x.i, StringComparer.OrdinalIgnoreCase);
        foreach (var required in new[] { "accountId", "itemId", "country", "language", "link" })
            if (!columns.ContainsKey(required))
                throw new InvalidDataException($"Missing merchant CSV column {required}.");

        var offers = new Dictionary<(string, string, string, string), Offer>();
        while (!csv.EndOfData)
        {
            var fields = csv.ReadFields()!;
            if (fields.Length != headers.Length)
                throw new InvalidDataException(
                    $"Invalid merchant CSV row near line {csv.LineNumber}."
                );
            string Get(string key) => columns.TryGetValue(key, out var i) ? fields[i].Trim() : "";
            var account = Get("accountId");
            var item = Get("itemId");
            var country = Get("country").ToUpperInvariant();
            var language = Get("language").ToLowerInvariant();
            if (
                account.Length == 0
                || item.Length == 0
                || country.Length != 2
                || !country.All(char.IsAsciiLetter)
                || !LanguageTag().IsMatch(language)
                || OptionalImports.WebUrl(Get("link")) is not { } url
            )
                throw new InvalidDataException(
                    $"Invalid merchant identity, locale or landing URL near line {csv.LineNumber}."
                );
            var row = new Offer(
                account,
                item,
                country,
                language,
                url.AbsoluteUri,
                Empty(Get("title")),
                Empty(Get("description"))
            );
            var id = (account, item, country, language);
            if (offers.TryGetValue(id, out var prior) && prior != row)
                throw new InvalidDataException(
                    $"Conflicting merchant offer near line {csv.LineNumber}."
                );
            offers[id] = row;
        }

        var byUrl = pages
            .Where(p => OptionalImports.WebUrl(p.Url) != null)
            .ToLookup(p => new Uri(p.Url).AbsoluteUri, StringComparer.Ordinal);
        var result = new List<MerchantObservation>();
        foreach (var landing in offers.Values.GroupBy(o => o.Url))
        {
            var matched = byUrl[landing.Key].ToArray();
            var page = matched.Length == 1 ? matched[0] : null;
            var capture = page?.Document;
            if (page != null && capture == null && !string.IsNullOrWhiteSpace(evidenceDirectory))
                capture = Reporting.RunSnapshotStore.LoadPageEvidence(evidenceDirectory, page.Url)?.Document;
            var doc = capture?.Rendered ?? capture?.Raw;
            var language = doc?.Language?.Trim().ToLowerInvariant();
            var sameLanguage = landing.Where(o => LanguageMatches(o.Language, language)).ToArray();
            // A language-neutral landing page shared by variants cannot identify the displayed offer.
            var region = Region(language);
            var eligible = sameLanguage
                .Where(o =>
                    region == null || region.Equals(o.Country, StringComparison.OrdinalIgnoreCase)
                )
                .ToHashSet();
            var ambiguous = eligible.Count > 1;
            foreach (var offer in landing)
            {
                var coverage = Coverage(
                    page,
                    capture,
                    matched.Length,
                    landing.Key,
                    eligible.Contains(offer),
                    ambiguous
                );
                var title = coverage == "matched" ? Empty(page!.Title) : null;
                var description =
                    coverage == "matched" && doc!.DescriptionCaptureTruncated != true
                        ? Empty(page!.MetaDescription)
                        : null;
                result.Add(
                    new(
                        offer.Account,
                        offer.Item,
                        offer.Country,
                        offer.Language,
                        offer.Url,
                        coverage,
                        offer.Title,
                        title,
                        Compare(offer.Title, title),
                        offer.Description,
                        description,
                        Compare(offer.Description, description)
                    )
                );
            }
        }
        return result;
    }

    private static string Coverage(
        SnapshotPage? page,
        DocumentCapture? capture,
        int matches,
        string landing,
        bool eligible,
        bool ambiguous
    )
    {
        if (page == null)
            return matches == 0 ? "unmatched landing URL" : "ambiguous landing URL";
        if (page.StatusCode is < 200 or >= 300 || capture == null)
            return "landing content unavailable";
        if (
            capture.Rendered == null
            && (capture.Raw == null || page.Http?.TextTruncated == true)
        )
            return "landing content unavailable";
        if (
            page.FinalUrl.Length > 0
            && (
                OptionalImports.WebUrl(page.FinalUrl) is not { } final
                || final.AbsoluteUri != landing
            )
        )
            return "landing content unavailable";
        if (
            new Uri(landing).Fragment.Length > 0
            && (
                OptionalImports.WebUrl(capture.BrowserUrl) is not { } observed
                || observed.AbsoluteUri != landing
            )
        )
            return "landing fragment unobserved";
        if (!eligible)
            return "page locale unavailable or different";
        return ambiguous ? "shared URL has ambiguous offer identity" : "matched";
    }

    private static string? Region(string? language)
    {
        if (string.IsNullOrEmpty(language))
            return null;
        var parts = language.Split('-');
        var i =
            parts.Length > 1 && parts[1].Length == 4 && parts[1].All(char.IsAsciiLetter) ? 2 : 1;
        return i < parts.Length && parts[i].Length == 2 && parts[i].All(char.IsAsciiLetter)
            ? parts[i]
            : null;
    }

    private static bool LanguageMatches(string offer, string? page) =>
        page != null
        && (
            offer == page
            || (!offer.Contains('-') && page.StartsWith(offer + "-", StringComparison.Ordinal))
        );

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool? Compare(string? feed, string? page) =>
        feed == null || page == null
            ? null
            : Whitespace()
                .Replace(feed.Trim(), " ")
                .Equals(Whitespace().Replace(page.Trim(), " "), StringComparison.Ordinal);
}
