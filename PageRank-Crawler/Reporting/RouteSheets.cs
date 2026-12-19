using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class RouteSheets
{
    private const string Islands = "Content Islands", Critical = "Critical Paths", Changes = "Graph Changes";

    internal static void Write(ExcelPackage package, RunSnapshot run, SearchInputs plan,
        IReadOnlyList<StoreSite> sites, int limit)
    {
        var graphs = new[] { new RouteGraph(run, false), new RouteGraph(run, true) };
        var structural = graphs[0];
        var labels = TargetUrls(run, plan, sites).ToLookup(t => t.Url, t => t.Label, StringComparer.Ordinal);
        var targets = labels.Where(group => structural.Destinations.ContainsKey(group.Key))
            .GroupBy(group => structural.Destinations[group.Key])
            .ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(group => group.Select(label =>
                group.Key == structural.Pages[g.Key].Url ? label : $"{label} via {structural.Landing(group.Key)}")).Distinct()));
        var saved = run.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var unknown = run.Pages.Where(p => p.InSitemap).Select(p => p.Url)
            .Concat(labels.Select(group => group.Key)).Append(run.StartUrl)
            .Where(url => !structural.Destinations.ContainsKey(url)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var sitemap = structural.Pages.Where((p, v) => v != structural.Root && p.InSitemap && structural.In[v] == 0).Count();
        var audits = graphs.Select(graph => new RouteAudit(graph, targets)).ToArray();
        var coverage = Coverage(run, structural.Preview);
        var counts = string.Join(" ", graphs.Select(g => g.Root < 0 ? $"{g.Name} start unknown."
            : $"{g.Name} reached {g.Home.Order.Count}/{g.Pages.Length}."));
        if (structural.Root >= 0) counts += $" Sitemap-only candidates — {sitemap}.";
        var islands = new Sheet(package, Islands, limit, coverage,
            counts + " Followed HTTP 200 HTML, including nonindexable transit. Editorial requires main content. Structural includes menus. No path means unobserved. Depth zero may be a manual or sitemap seed. Compare graph and weak component IDs together.",
            [("Graph", 19), ("URL", 50), ("Finding", 30), ("Target evidence", 39), ("Next step", 44),
            ("Shortest click path", 66), ("Clicks", 14), ("Followed in", 16), ("Followed out", 16),
            ("Weak component", 20), ("Members", 15), ("Previous URL", 48), ("Link href", 48),
            ("Sitemap", 14), ("Crawl depth", 17), ("Indexable", 14), ("Reason", 25), ("Status", 15),
            ("Betweenness rank", 22), ("Sample score", 18), ("Articulation", 17)]);
        var methods = graphs.Select((g, i) =>
            $"{g.Name} — {audits[i].Samples}/{g.Pages.Length} sources, {audits[i].Impacts.Count}/{audits[i].Candidates} removals tested, {g.Missing} unresolved destinations.");
        var critical = new Sheet(package, Critical, limit, coverage, string.Join(" ", methods) +
            " Directed Brandes sums use evenly spaced URLs. Each test removes a URL or all links for a directed pair. Loss excludes the URL itself. Witness paths and up to three lost targets shown.",
            [("Graph", 19), ("Removal", 25), ("Remove page or source URL", 47), ("Link destination", 48),
            ("Lost pages", 17), ("Lost targets", 17), ("Lost target examples", 49), ("Next step", 49),
            ("Witness URL", 49), ("Before", 66), ("Alternate after removal", 66), ("Link href", 48),
            ("Page rank by betweenness", 25), ("Score", 17), ("Removed page or destination target", 48)]);
        var baseline = plan.Baseline;
        var oldStructural = baseline == null ? null : new RouteGraph(baseline, false);
        var changes = new Sheet(package, Changes, limit, coverage, oldStructural == null
            ? "No baseline. Supply --baseline and use redirects in --search-plan to pair production and staging URLs."
            : $"Baseline · {Coverage(oldStructural.Run, oldStructural.Preview)} Compare Topic Clusters by one-to-one mapped peers only. Unmapped cross-origin routes are unknown.",
            [("Graph", 19), ("Route", 25), ("Baseline URL", 48), ("Tested URL", 48), ("Mapping", 48),
            ("Community", 39), ("Next step", 44), ("Baseline path", 66), ("Tested path", 66),
            ("Old cluster", 17), ("New cluster", 17), ("Baseline landing", 48), ("Tested landing", 48)]);
        for (var i = 0; i < graphs.Length; i++)
        {
            var graph = graphs[i];
            var audit = audits[i];
            var sizes = audit.Cuts.Component.CountBy(x => x).ToDictionary();
            foreach (var v in Enumerable.Range(0, graph.Pages.Length))
            {
                var p = graph.Pages[v];
                var component = audit.Cuts.Component[v];
                var depth = graph.Home.Distance[v];
                var step = graph.Home.Previous[v];
                var finding = graph.Root < 0 ? "Unknown start" : v == graph.Root ? "Start"
                    : depth >= 0 ? "Reachable"
                    : graph.In[v] == 0 ? p.InSitemap && structural.In[v] == 0 ? "Sitemap-only candidate" : "Orphan"
                    : component != audit.Cuts.Component[graph.Root] ? "Disconnected component" : "No directed path";
                string action = graph.Root < 0 ? "Capture the start and its final URL."
                    : depth >= 0 ? "Check the route before changing links."
                    : i == 1 && structural.Home.Distance[v] >= 0 ? "Verify region capture. Add a relevant main-content link if needed."
                    : "Check seed and crawl coverage. Add a followed link from a reachable hub if appropriate.";
                islands.Add(graph.Name, p.Url, finding, targets.GetValueOrDefault(v), action, graph.Path(v),
                    depth >= 0 ? depth : null, graph.In[v], graph.Out[v].Length, component + 1, sizes[component],
                    step == null ? null : graph.Pages[step.From].Url, step?.Href, p.InSitemap, p.Depth, p.Indexable,
                    p.IndexableReason, p.StatusCode, audit.Rank[v] > 0 ? audit.Rank[v] : null, audit.Scores[v],
                    audit.Cuts.Articulations.Contains(v));
            }

            // Keep uncrawled sitemap entries, failed targets and missing starts visible.
            foreach (var url in unknown)
            {
                var p = saved.GetValueOrDefault(url);
                islands.Add(graph.Name, url, "Unknown — excluded", string.Join(", ", labels[url]),
                    "Capture an internal allowed HTML destination. Check response and redirects.", "Unknown",
                    null, null, null, null, null, null, null, p?.InSitemap, p?.Depth, p?.Indexable, p?.IndexableReason, p?.StatusCode);
            }
            foreach (var row in audit.Impacts.OrderByDescending(r => r.LostTargets).ThenByDescending(r => r.Lost))
            {
                var v = row.Node;
                critical.Add(graph.Name, row.Kind, graph.Pages[row.Link?.From ?? v].Url, row.Link == null ? null : graph.Pages[v].Url,
                    row.Lost, row.LostTargets, row.TargetExamples, row.Action, row.Witness < 0 ? null : graph.Pages[row.Witness].Url,
                    row.Before, row.After, row.Link?.Href, row.Link == null && audit.Rank[v] > 0 ? audit.Rank[v] : null,
                    row.Link == null ? audit.Scores[v] : null, targets.GetValueOrDefault(v));
            }
            if (oldStructural == null) continue;
            var old = i == 0 ? oldStructural : new RouteGraph(oldStructural.Run, true);
            foreach (var row in RouteComparison.Compare(old, graph, plan.Redirects))
                changes.Add(graph.Name, row.Result, row.Source, row.Destination, row.Mapping, row.Community, row.Action,
                    row.Before, row.After, row.OldCluster, row.NewCluster, old.Landing(row.Source), graph.Landing(row.Destination));
        }
        islands.Finish();
        critical.Finish();
        changes.Finish();
    }

    private static string Coverage(RunSnapshot run, bool preview)
    {
        var limit = run.Limits is { } l ? $"Caps of {l.MaxPages} pages, depth {l.MaxDepth}, {l.MaxPerPattern} per pattern"
            : "Crawl caps unknown";
        var omitted = run.Patterns.Sum(p => Math.Max(0L, (long)p.Discovered - p.Crawled));
        var when = run.CrawledAt == default ? "date unknown" : run.CrawledAt.ToString("O");
        return $"{(preview ? "Preview · noindex · " : "")}{run.StartUrl} · {when}. {limit}. " +
            $"Pattern omissions recorded — {omitted}. Coverage may be partial. Verify missing links and seeds.";
    }

    private static IEnumerable<(string Url, string Label)> TargetUrls(RunSnapshot run, SearchInputs plan, IReadOnlyList<StoreSite> sites)
    {
        foreach (var url in plan.PriorityUrls) yield return (url, "Priority URL");
        foreach (var pair in plan.Targets.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var mapped = plan.Redirects.GetValueOrDefault(pair.Value, pair.Value);
            var dest = RouteComparison.Project(plan.Baseline, run, mapped);
            yield return (dest, dest == pair.Value ? $"Target for {pair.Key}" : $"Target for {pair.Key} from {pair.Value}");
        }
        foreach (var site in sites.Where(s => !s.CanBeDirectory && s.StatusHolds.Length == 0 && s.IdentityHolds.Length == 0 &&
            (s.Eligible || s.LocationId != null || s.Address.Length > 0 || run.Visibility?.StoreUrls.Contains(s.Url) == true)))
            yield return (site.Url, "Store candidate");
    }

    private sealed class Sheet(ExcelPackage package, string name, int limit, string scope, string method,
        (string Label, int Width)[] columns)
    {
        private int _part, _row;
        private ExcelWorksheet? _sheet;

        public void Add(params object?[] values)
        {
            if (_sheet != null && _row == 4 + limit)
            {
                Finish();
                GoTo(_sheet.Cells["F1"], Part(name, ++_part), "Next sheet");
                _sheet = null;
            }
            _sheet ??= Start();
            _sheet.Row(++_row).Height = 84;
            for (var col = 0; col < values.Length; col++)
                _sheet.Cells[_row, col + 1].Value = values[col] is string value ? Fit(value) : values[col];
        }

        private static string Fit(string text) => text.Length <= 8192 ? text :
            text[..(char.IsHighSurrogate(text[8191]) ? 8191 : 8192)] + "… [truncated, replay snapshot]";

        private ExcelWorksheet Start()
        {
            _row = 4;
            var tab = package.Workbook.Worksheets.Add(Part(name, _part));
            tab.TabColor = Navy;
            tab.Cells["A1"].Value = name;
            Heading(tab.Cells["A1"], Navy);
            tab.Row(1).Height = 32;
            GoTo(tab.Cells["B1"], Islands, Islands);
            GoTo(tab.Cells["C1"], Critical, Critical);
            GoTo(tab.Cells["D1"], Summary, "Contents");
            GoTo(tab.Cells["E1"], Changes, Changes);
            GoTo(tab.Cells["G1"], "Link Detail", "Link Detail");
            tab.Cells["A2:G2"].Merge = tab.Cells["A3:G3"].Merge = true;
            tab.Cells["A2"].Value = Fit(scope);
            tab.Cells["A3"].Value = Fit(method);
            tab.Cells["A2:G3"].Style.WrapText = true;
            tab.Row(2).Height = 42;
            tab.Row(3).Height = 58;
            for (int i = 0; i < columns.Length; i++)
            {
                tab.Column(i + 1).Width = columns[i].Width;
                tab.Cells[4, i + 1].Value = columns[i].Label;
            }
            return tab;
        }

        public void Finish()
        {
            _sheet ??= Start();
            Table(_sheet, 4, _row, columns.Length, 2);
        }
    }
}
