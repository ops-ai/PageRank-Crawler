using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Gsc;

/// <summary>Reads an unzipped Performance export. Property rows have no URL or inspection data.</summary>
public static class SearchConsoleCsvReader
{
    public static GscImport Read(string directory)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Search Console export folder {directory} was not found.");
        if (!File.Exists(Path.Combine(directory, "Pages.csv")) && !File.Exists(Path.Combine(directory, "Queries.csv")))
            throw new FileNotFoundException($"Neither Pages.csv nor Queries.csv is in {directory}.");

        var csv = new GscCsvExport();
        var import = new GscImport { Source = "Search Console CSV export", Csv = csv };
        foreach (var row in Rows("Filters.csv", 2, "Filter", "Value"))
            csv.Filters.Add(new(row[0].Trim(), row[1].Trim()));

        var searchType = csv.Filter("Search type")?.ToLowerInvariant() switch
        {
            "web (text-based)" => "web",
            null or "" => "export filter unspecified",
            var type => type
        };

        foreach (var metric in Metrics("Pages.csv", "Top pages", "page"))
        {
            if (!Uri.TryCreate(metric.Key, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new InvalidDataException("Pages.csv contains an invalid page URL.");
            import.Pages.Add(new GscPageMetric
            {
                Url = metric.Key, Clicks = metric.Clicks, Impressions = metric.Impressions,
                Ctr = metric.Ctr!.Value, Position = metric.Position!.Value
            });
        }
        foreach (var metric in Metrics("Queries.csv", "Top queries", "query"))
            import.Queries.Add(new GscQueryRow
            {
                Query = metric.Key, Clicks = metric.Clicks, Impressions = metric.Impressions,
                Ctr = metric.Ctr!.Value, Position = metric.Position!.Value
            });

        // The other files slice the same traffic. Only the daily chart contributes to totals.
        var days = Metrics("Chart.csv", "Date", "date").ToList();
        if (days.Count > 0)
        {
            if (days.Any(day => !DateOnly.TryParseExact(day.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _)) || days.DistinctBy(day => day.Key).Count() != days.Count)
                throw new InvalidDataException("Chart.csv requires one row per date in yyyy-MM-dd format.");
            import.StartDate = days.MinBy(day => day.Key, StringComparer.Ordinal)!.Key;
            import.EndDate = days.MaxBy(day => day.Key, StringComparer.Ordinal)!.Key;
            import.TotalClicks = days.Sum(day => day.Clicks);
            import.TotalImpressions = days.Sum(day => day.Impressions);
        }

        import.Breakdowns.AddRange(days);
        import.Breakdowns.AddRange(Metrics("Countries.csv", "Country", "country"));
        import.Breakdowns.AddRange(Metrics("Devices.csv", "Device", "device"));
        import.Breakdowns.AddRange(Metrics("Search appearance.csv", "Search Appearance", "searchAppearance"));
        return import;

        IEnumerable<SearchBreakdown> Metrics(string file, string key, string dimension)
        {
            var required = dimension is "page" or "query" ? 5 : 3;
            foreach (var row in Rows(file, required, key, "Clicks", "Impressions", "CTR", "Position"))
            {
                yield return new SearchBreakdown(searchType, dimension, row[0], null,
                    Number(row[1], file, "Clicks"), Number(row[2], file, "Impressions"))
                {
                    Source = file,
                    Ctr = string.IsNullOrWhiteSpace(row[3]) ? null : Number(row[3], file, "CTR") / 100,
                    Position = string.IsNullOrWhiteSpace(row[4]) ? null : Number(row[4], file, "Position")
                };
            }
        }

        IEnumerable<string[]> Rows(string file, int required, params string[] columns)
        {
            var path = Path.Combine(directory, file);
            csv.FileRows[file] = null;
            if (!File.Exists(path)) yield break;

            csv.FileRows[file] = 0;
            using var rows = Parse(File.ReadAllText(path), file).GetEnumerator();
            if (!rows.MoveNext()) yield break;
            var header = rows.Current.Select(value => value.Trim()).ToArray();
            var indices = columns.Select(column => Array.FindIndex(header, name =>
                name.Equals(column, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (indices.Take(required).Contains(-1) || header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length)
                throw new InvalidDataException($"Unexpected columns in {file}. Expected {string.Join(", ", columns.Take(required))}.");

            while (rows.MoveNext())
            {
                var values = rows.Current;
                if (values.Length != header.Length || indices.Take(required).Any(i => string.IsNullOrWhiteSpace(values[i])))
                    throw new InvalidDataException($"Invalid row {csv.FileRows[file] + 2} in {file}.");
                csv.FileRows[file]++;
                yield return indices.Select(i => i < 0 ? "" : values[i]).ToArray();
            }
        }
    }

    private static double Number(string text, string file, string field)
    {
        text = text.Trim();
        if (field == "CTR" && text.EndsWith('%')) text = text[..^1];
        if (text.Contains(',') && !Regex.IsMatch(text, @"\A[0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]+)?\z") ||
            !double.TryParse(text, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value < 0 ||
            field == "CTR" && value > 100 || field is "Clicks" or "Impressions" && value != Math.Truncate(value))
            throw new InvalidDataException($"Invalid {field} in {file}.");
        return value;
    }

    private static IEnumerable<string[]> Parse(string text, string file)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                    field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                    quoted = false;

                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    if (fields.Any(value => value.Length > 0))
                        yield return fields.ToArray();
                    fields.Clear();
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (quoted) throw new InvalidDataException($"Unclosed quote in {file}.");
        fields.Add(field.ToString());
        if (fields.Any(value => value.Length > 0))
            yield return fields.ToArray();
    }
}
