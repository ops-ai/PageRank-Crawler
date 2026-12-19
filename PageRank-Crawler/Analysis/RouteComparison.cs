using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal sealed record RouteChange(string Source, string Destination, string Mapping, string Result, string Community,
    string Before, string After, string OldCluster, string NewCluster, string Action);

internal static class RouteComparison
{
    // The plan accepts replacement URLs expressed on the production origin.
    // Only an explicitly supplied destination may be projected to staging.
    internal static string Project(RunSnapshot? baseline, RunSnapshot run, string url)
    {
        if (Uri.TryCreate(baseline?.StartUrl, UriKind.Absolute, out var before)
            && Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var after))
        {
            var origin = before.GetLeftPart(UriPartial.Authority);
            if (url.StartsWith(origin + "/", StringComparison.Ordinal))
                return after.GetLeftPart(UriPartial.Authority) + url[origin.Length..];
        }
        return url;
    }

    internal static IEnumerable<RouteChange> Compare(RouteGraph old, RouteGraph current,
        IReadOnlyDictionary<string, string> redirects)
    {
        var sameOrigin = Uri.TryCreate(old.Run.StartUrl, UriKind.Absolute, out var a) &&
            Uri.TryCreate(current.Run.StartUrl, UriKind.Absolute, out var b) && a.Authority == b.Authority && a.Scheme == b.Scheme;
        var urls = old.Pages.Select(p => p.Url).Concat(redirects.Keys).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        var rows = urls.Select(source =>
        {
            var mapped = redirects.TryGetValue(source, out var value);
            var dest = mapped ? Project(old.Run, current.Run, value!) : sameOrigin ? source : "";
            return (source, dest, mapping: mapped ? $"Plan → {value}" : sameOrigin ? "Same URL" : "Unmapped",
                left: old.Destinations.GetValueOrDefault(source, -1), right: current.Destinations.GetValueOrDefault(dest, -1));
        }).ToArray();

        // The cluster IDs are local. Compare sets of one-to-one matched URL
        // identities only. Redirect aliases and many-to-one moves must not
        // inflate overlap or manufacture community shifts.
        var editorial = old.Name == "Editorial";
        var previous = WeightedLouvain.Partition(TopicGraph.Build(old.Run, editorial));
        var next = WeightedLouvain.Partition(TopicGraph.Build(current.Run, editorial));
        var pairs = rows.Where(r => r.left >= 0 && r.right >= 0).Select(r => (r.left, r.right)).Distinct().ToArray();
        var unique = pairs.CountBy(pair => pair.left).ToDictionary();
        var reverse = pairs.CountBy(pair => pair.right).ToDictionary();
        var groups = new Dictionary<(int, int), (int Old, int New)>();
        foreach (var pair in pairs)
        {
            if (unique[pair.left] != 1 || reverse[pair.right] != 1 ||
                !previous.TryGetValue(old.Pages[pair.left].Url, out var prior) ||
                !next.TryGetValue(current.Pages[pair.right].Url, out var now)) continue;
            groups.Add(pair, (prior, now));
        }
        var beforeCount = groups.Values.CountBy(pair => pair.Old).ToDictionary();
        var afterCount = groups.Values.CountBy(pair => pair.New).ToDictionary();
        var common = groups.Values.CountBy(pair => pair).ToDictionary();
        foreach (var (source, dest, mapping, left, right) in rows)
        {
            bool known = left >= 0 && right >= 0 && old.Root >= 0 && current.Root >= 0;
            var result = !known ? "Unknown"
                : (old.Home.Distance[left], current.Home.Distance[right]) switch
                {
                    (< 0, >= 0) => "Route gained",
                    (>= 0, < 0) => "Route lost",
                    (< 0, < 0) => "No path in either run",
                    var (d1, d2) when d1 != d2 => $"Clicks {d1} → {d2}",
                    _ => "Same depth"
                };
            string community = "Unknown — check eligibility and mapping", oldId = "", newId = "";
            if (groups.TryGetValue((left, right), out var group))
            {
                oldId = $"{old.Name[0]}{group.Old + 1:D4}";
                newId = $"{current.Name[0]}{group.New + 1:D4}";
                int intersection = common[group];
                int lost = beforeCount[group.Old] - intersection;
                int gained = afterCount[group.New] - intersection;
                community = lost + gained > 0 ? $"Shift among mapped peers (−{lost}, +{gained})"
                    : intersection == 1 ? "No comparable peers" : $"Same mapped peers ({intersection - 1})";
            }
            var action = !known ? "Map this URL and capture both start pages and destinations."
                : current.Home.Distance[right] < 0 ? "Verify coverage, then restore a followed route from the nearest reachable hub."
                : community.StartsWith("Shift", StringComparison.Ordinal) ? "Check which related pages moved and review their contextual links."
                : "Verify the landing page and compare the two click paths.";
            yield return new(source, dest, mapping, result, community, old.Path(left), current.Path(right), oldId, newId, action);
        }
    }
}
