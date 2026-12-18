using System.Globalization;
using System.Text;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Gsc;

/// <summary>
/// Reads the CSV files from a Search Console performance export (Pages.csv, Queries.csv, Chart.csv).
/// The export has no query-to-page pairing and no URL inspection data, so query rows carry an empty page.
/// </summary>
public static class SearchConsoleCsvReader
{
    public static GscImport Read(string directory)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Search Console export folder {directory} was not found.");

        var pagesPath = Path.Combine(directory, "Pages.csv");
        var queriesPath = Path.Combine(directory, "Queries.csv");
        if (!File.Exists(pagesPath) && !File.Exists(queriesPath))
            throw new FileNotFoundException($"Neither Pages.csv nor Queries.csv is in {directory}.");

        var import = new GscImport { Source = "Search Console CSV export" };
        foreach (var row in Rows(pagesPath))
        {
            if (row[0].Length == 0)
                continue;

            import.Pages.Add(new GscPageMetric
            {
                Url = row[0],
                Clicks = Number(row, 1),
                Impressions = Number(row, 2),
                Ctr = Number(row, 3) / 100,
                Position = Number(row, 4)
            });
        }

        foreach (var row in Rows(queriesPath))
        {
            if (row[0].Length == 0)
                continue;

            import.Queries.Add(new GscQueryRow
            {
                Query = row[0],
                Clicks = Number(row, 1),
                Impressions = Number(row, 2),
                Ctr = Number(row, 3) / 100,
                Position = Number(row, 4)
            });
        }

        var days = Rows(Path.Combine(directory, "Chart.csv")).Where(row => row[0].Length > 0).ToList();
        if (days.Count > 0)
        {
            var dates = days.Select(row => row[0]).Order(StringComparer.Ordinal).ToList();
            import.Breakdowns.AddRange(days.Select(row => new SearchBreakdown("export filter unspecified", "date", row[0], null, Number(row, 1), Number(row, 2))));
            import.StartDate = dates[0];
            import.EndDate = dates[^1];
            import.TotalClicks = days.Sum(row => Number(row, 1));
            import.TotalImpressions = days.Sum(row => Number(row, 2));
        }

        return import;
    }

    private static IEnumerable<string[]> Rows(string path)
    {
        if (!File.Exists(path))
            yield break;

        var first = true;
        foreach (var fields in Parse(File.ReadAllText(path)))
        {
            if (first)
            {
                first = false;
                continue;
            }

            yield return fields;
        }
    }

    private static double Number(string[] row, int index)
    {
        if (index >= row.Length)
            return 0;

        var text = row[index].Trim().TrimEnd('%').Replace(",", "", StringComparison.Ordinal);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static IEnumerable<string[]> Parse(string text)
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

        fields.Add(field.ToString());
        if (fields.Any(value => value.Length > 0))
            yield return fields.ToArray();
    }
}
