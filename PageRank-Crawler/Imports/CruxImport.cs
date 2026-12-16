using System.Globalization;
using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Imports;

internal static class CruxImport
{
    internal static List<CruxObservation> Read(
        IEnumerable<JsonElement> input,
        IEnumerable<SnapshotPage> pages
    )
    {
        var records =
            new Dictionary<(string Scope, string Subject, string Device), CruxObservation>();
        var conflicts = new HashSet<(string Scope, string Subject, string Device)>();
        foreach (var response in input)
        {
            if (
                response.Property("error").Property("code")
                    is { ValueKind: JsonValueKind.Number } code
                && code.TryGetInt32(out var status)
                && status == 404
            )
                continue;
            var record = response.Property("record");
            if (record.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected a CrUX queryRecord response.");
            var key = record.Property("key");
            var device = key.Text("formFactor");
            if (device is not ("PHONE" or "DESKTOP"))
                continue;
            var url = key.Text("url");
            var origin = key.Text("origin");
            if (
                (url == null) == (origin == null)
                || OptionalImports.WebUrl(url ?? origin) is not { } parsed
            )
                throw new InvalidDataException("CrUX record requires exactly one URL or origin.");
            if (
                origin != null
                && (
                    parsed.AbsolutePath != "/"
                    || parsed.Query.Length != 0
                    || parsed.Fragment.Length != 0
                )
            )
                throw new InvalidDataException("CrUX origin includes a path, query or fragment.");
            string scope = origin == null ? "URL" : "origin";
            var subject =
                origin == null
                    ? OptionalImports.UrlKey(parsed)
                    : parsed.GetLeftPart(UriPartial.Authority);
            var period = record.Property("collectionPeriod");
            var start = Date(period.Property("firstDate"));
            var end = Date(period.Property("lastDate"));
            if (end < start)
                throw new InvalidDataException("Invalid CrUX collection period.");
            var metrics = record.Property("metrics");
            var row = new CruxObservation(
                "",
                subject,
                scope,
                device,
                start,
                end,
                P75(metrics, "cumulative_layout_shift"),
                Milliseconds(metrics, "interaction_to_next_paint"),
                Milliseconds(metrics, "largest_contentful_paint")
            );
            Save(scope, subject, row);
            var details = response.Property("urlNormalizationDetails");
            if (
                scope == "URL"
                && OptionalImports.WebUrl(details.Text("normalizedUrl")) is { } normalized
                && OptionalImports.UrlKey(normalized) == subject
                && OptionalImports.WebUrl(details.Text("originalUrl")) is { } original
                && original.GetLeftPart(UriPartial.Authority)
                    == parsed.GetLeftPart(UriPartial.Authority)
                && OptionalImports.UrlKey(original) != subject
            )
                Save(
                    "normalized URL",
                    OptionalImports.UrlKey(original),
                    row with
                    {
                        Scope = "normalized URL",
                    }
                );

            void Save(string kind, string lookup, CruxObservation observation)
            {
                var id = (kind, lookup, device);
                if (records.TryGetValue(id, out var prior))
                {
                    if (prior.PeriodEnd > end)
                        return;
                    if (prior.PeriodEnd == end)
                    {
                        if (observation != prior)
                            conflicts.Add(id);
                        return;
                    }
                    conflicts.Remove(id);
                }
                records[id] = observation;
            }
        }
        if (conflicts.Count > 0)
            throw new InvalidDataException(
                "Conflicting CrUX records for the latest period end of a subject and device."
            );
        var result = new List<CruxObservation>();
        foreach (var page in pages)
        {
            if (OptionalImports.WebUrl(page.Url) is not { } uri)
                continue;
            foreach (var device in new[] { "PHONE", "DESKTOP" })
            {
                var exact = records.GetValueOrDefault(("URL", OptionalImports.UrlKey(uri), device));
                var row = exact;
                if (!HasMetrics(row))
                    row = records.GetValueOrDefault(
                        ("normalized URL", OptionalImports.UrlKey(uri), device)
                    );
                if (!HasMetrics(row))
                    row = records.GetValueOrDefault(
                        ("origin", uri.GetLeftPart(UriPartial.Authority), device)
                    );
                if (HasMetrics(row))
                    result.Add(row! with { Page = page.Url });
            }
        }
        return result;
    }

    private static bool HasMetrics(CruxObservation? r) =>
        r != null && (r.ClsP75.HasValue || r.InpP75Ms.HasValue || r.LcpP75Ms.HasValue);

    private static DateOnly Date(JsonElement date)
    {
        int Part(string name) =>
            date.Property(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n)
                ? n
                : 0;
        try
        {
            return new DateOnly(Part("year"), Part("month"), Part("day"));
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidDataException("Missing or invalid CrUX collection date.", ex);
        }
    }

    private static decimal? P75(JsonElement metrics, string name)
    {
        var value = metrics.Property(name).Property("percentiles").Property("p75");
        return
            value.ValueKind is (JsonValueKind.Number or JsonValueKind.String)
            && decimal.TryParse(
                value.ToString(),
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var n
            )
            && n >= 0
            ? n
            : null;
    }

    private static int? Milliseconds(JsonElement metrics, string name) =>
        P75(metrics, name) is { } n && n <= int.MaxValue && decimal.Truncate(n) == n
            ? (int)n
            : null;
}
