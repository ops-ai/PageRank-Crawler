using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public sealed class WhatIfRow
{
    public string Url { get; set; } = "";

    public double Before { get; set; }

    public double After { get; set; }

    public double Delta { get; set; }
}

public static class WhatIfEngine
{
    public static IReadOnlyList<WhatIfRow> Apply(RunSnapshot snapshot, IEnumerable<(string Action, string From, string To)> edits, ICollection<string> warnings)
    {
        var pages = snapshot.Pages.Where(page => page.Indexable).ToDictionary(page => page.Url, StringComparer.Ordinal);
        var edges = RankGraph.IndexableEdges(snapshot)
            .GroupBy(edge => (edge.From, edge.To))
            .ToDictionary(group => group.Key, group => group.Sum(edge => edge.Weight));

        foreach (var (action, from, to) in edits)
        {
            if (!pages.ContainsKey(from) || !pages.ContainsKey(to))
            {
                warnings.Add($"Skipped {action} {from} -> {to} because both URLs must be indexable pages in the latest crawl");
                continue;
            }

            var key = (from, to);
            if (action.Equals("remove", StringComparison.OrdinalIgnoreCase))
                edges.Remove(key);
            else if (action.Equals("add", StringComparison.OrdinalIgnoreCase))
                edges.TryAdd(key, 1);
            else
                warnings.Add($"Unknown action \"{action}\"");
        }

        var after = PageRankMath.Compute(pages.Keys.ToList(), edges.Select(pair => (pair.Key.From, pair.Key.To, pair.Value)).ToList());
        return pages.Values
            .Select(page => new WhatIfRow
            {
                Url = page.Url,
                Before = page.IndexablePageRank,
                After = after.GetValueOrDefault(page.Url),
                Delta = after.GetValueOrDefault(page.Url) - page.IndexablePageRank
            })
            .OrderByDescending(row => Math.Abs(row.Delta))
            .ToList();
    }

    public static List<(string Action, string From, string To)> ReadCsv(string path)
    {
        var edits = new List<(string Action, string From, string To)>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("action", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = line.Split(',', 3, StringSplitOptions.TrimEntries);
            if (parts.Length == 3)
                edits.Add((parts[0], parts[1], parts[2]));
        }

        return edits;
    }
}
