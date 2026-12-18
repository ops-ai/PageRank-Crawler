using Microsoft.VisualBasic.FileIO;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public sealed class WhatIfRow
{
    public string Url { get; set; } = "";

    public double Before { get; set; }

    public double After { get; set; }

    public double Delta { get; set; }
    public int? DepthBefore { get; set; }
    public int? DepthAfter { get; set; }
    public string Estimate { get; set; } = "";
}

public static class WhatIfEngine
{
    public static IReadOnlyList<WhatIfRow> Apply(RunSnapshot snapshot, IEnumerable<(string Action, string From, string To)> edits, ICollection<string> warnings)
    {
        var graph = new SimulationGraph(snapshot);
        var selected = new List<LinkEdit>();
        foreach (var group in edits.GroupBy(edit => (edit.From, edit.To)))
        {
            var (from, to) = group.Key;
            var actions = group.Select(e => e.Action.Trim().ToLowerInvariant()).Distinct().ToArray();
            var edit = new LinkEdit(actions[0], from, to);
            var problem = actions.Length > 1 ? "conflicting actions" : graph.Problem(edit);
            if (problem != null)
                warnings.Add($"Skipped {from} -> {to} ({problem}).");
            else
                selected.Add(edit);
        }

        var before = graph.Before;
        var after = graph.Evaluate(selected);
        return before.Rank.Select(pair => new WhatIfRow
        {
            Url = pair.Key, Before = pair.Value, After = after.Rank[pair.Key], Delta = after.Rank[pair.Key] - pair.Value,
            DepthBefore = before.Depth.TryGetValue(pair.Key, out var old) ? old : null,
            DepthAfter = after.Depth.TryGetValue(pair.Key, out var current) ? current : null,
            Estimate = graph.Graph.Preview ? "Local noindex preview" : "Local indexable HTML"
        }).OrderByDescending(row => Math.Abs(row.Delta)).ThenBy(row => row.Url, StringComparer.Ordinal).ToList();
    }

    public static List<(string Action, string From, string To)> ReadCsv(string path)
    {
        var edits = new List<(string Action, string From, string To)>();
        using var parser = new TextFieldParser(path);
        parser.SetDelimiters(",");
        while (!parser.EndOfData)
        {
            if (parser.ReadFields() is not [var action, var from, var to])
                throw new InvalidDataException("Each edit must have action,from,to. Quote URLs containing commas.");
            if (action.Equals("action", StringComparison.OrdinalIgnoreCase)) continue;
            edits.Add((action, from, to));
        }
        return edits;
    }
}
