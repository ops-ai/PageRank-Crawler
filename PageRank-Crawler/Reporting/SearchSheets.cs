using OfficeOpenXml;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class SearchSheets
{
    private const string Targets = "Search Targets", Ranking = "Ranking Pages", Launch = "Launch Checks";
    private static readonly (string Title, int Width)[] Columns =
    [
        ("Query", 36), ("Brand intent", 17), ("Priority", 24), ("Impressions", 17), ("Clicks", 13),
        ("CTR", 13), ("Avg position", 16), ("Leading URL", 46), ("Target URL", 46), ("Alignment", 32),
        ("Next step", 60), ("Prior position", 17), ("Position change", 18), ("Prior clicks", 15),
        ("Click change", 16), ("Prior impressions", 20), ("URLs observed", 18), ("Leading URL position", 22),
        ("Target evidence", 42), ("Brand evidence", 40), ("Prior leading URL", 46), ("Prior CTR", 15)
    ];

    internal static void Write(ExcelPackage package, RunSnapshot run, SearchInputs inputs,
        IReadOnlyList<StoreSite> sites, int limit)
    {
        var source = !run.GscImported && inputs.Baseline?.GscImported == true ? inputs.Baseline : run;
        var sheets = package.Workbook.Worksheets;
        var planning = source.GscImported || inputs.Targets.Count > 0;
        var launch = inputs.Baseline != null || inputs.PriorityUrls.Length > 0 || inputs.Redirects.Count > 0;
        if (planning)
        {
            var rows = SearchPlan.Build(source, inputs.Brands, inputs.Targets, inputs.AmbiguousBrands, run);
            var gsc = source.Gsc;
            var type = gsc?.Csv == null ? "Web" : gsc.Csv.Filter("Search type") ?? "Search type unknown";
            var dates = string.IsNullOrEmpty(gsc?.StartDate) ? "Period unavailable" : $"{gsc.StartDate} to {gsc.EndDate}";
            var prior = string.IsNullOrEmpty(gsc?.PreviousStartDate) ? "No comparison window" :
                $"Previous {gsc.PreviousStartDate} to {gsc.PreviousEndDate}";
            string[] notes = [
                $"Search evidence from {source.Host}. {gsc?.Source} {type}. {dates}. {prior}.",
                "Property averages reflect observed impressions across the property. A lower position number is better. Averages cannot establish first-place frequency or local Maps rank.",
                $"Proposed destinations use the tested crawl on {run.Host}. Matching paths across origins do not verify live routing.",
                "Leading URL has the most returned impressions for this query among in-scope pages. Several URLs may serve distinct intents. Page rows cannot be summed to recover property totals.",
                "Missing rows are unknown. Google may omit queries. Use Ranking Pages for returned URL pairs. Proposed URLs require owner verification.",
                inputs.Brands.Length == 0 ? "No brand list supplied. Brand intent stays unknown." :
                    "Brand phrases supplied by the operator — " + string.Join(", ", inputs.Brands),
                "Ambiguous terms — " + (inputs.AmbiguousBrands.Length == 0 ? "None supplied" : string.Join(", ", inputs.AmbiguousBrands)),
                .. (gsc?.QueryWarnings ?? [])
            ];
            var part = 0;
            var row = 4;
            var sheet = Start();
            sheets.MoveAfter(Targets, "Negative Signals");
            GoTo(sheets[Fix].Cells["G1"], Targets, Targets);
            foreach (var entry in rows)
            {
                if (row == 4 + limit)
                {
                    Finish();
                    GoTo(sheet.Cells["G1"], Part(Targets, ++part), "Next sheet");
                    sheet = Start();
                    row = 4;
                }
                var lead = entry.Pages.FirstOrDefault();
                var current = entry.Current;
                var previous = entry.Previous;
                object?[] values = [entry.Query, entry.Brand, entry.Priority, current?.Impressions, current?.Clicks,
                    current?.Ctr, current?.Position, lead?.Page, entry.TargetUrl, entry.Alignment, entry.NextStep,
                    previous?.Position, entry.PositionChange, previous?.Clicks, entry.ClickChange, previous?.Impressions,
                    lead == null ? null : entry.Pages.Count, lead?.Position, entry.TargetReason, entry.BrandReason,
                    entry.PreviousPages.FirstOrDefault()?.Page, previous?.Ctr];
                row++;
                for (int i = 0; i < values.Length; i++) sheet.Cells[row, i + 1].Value = values[i];
                sheet.Row(row).Height = 96;
            }
            Finish();
            ExcelReport.Add(package, Ranking, rows.DistinctBy(r => r.Query).SelectMany(r =>
                r.Pages.Select(p => (Page: p, Window: dates)).Concat(r.PreviousPages.Select(p => (Page: p, Window: prior)))
                    .Select(x => new { x.Page.Query, x.Window, x.Page.Page, x.Page.Impressions, x.Page.Clicks,
                        x.Page.Ctr, x.Page.Position, r.TargetUrl, r.Brand })),
                "No paired query and page evidence. Use a Search Console API import to identify landing pages.", limit);
            ExcelReport.Add(package, "Search Scope", notes.Select(note => new { SearchEvidence = note }),
                limit: limit);
            foreach (var scope in sheets.Where(s => s.Name.StartsWith("Search Scope", StringComparison.Ordinal)))
            {
                scope.Column(1).Width = 110;
                for (var i = 2; i <= scope.Dimension.End.Row; i++) scope.Row(i).Height = 60;
            }

            ExcelWorksheet Start()
            {
                var tab = sheets.Add(Part(Targets, part));
                tab.TabColor = Teal;
                tab.Cells["A1:B1"].Merge = true;
                tab.Cells["A1"].Value = tab.Name;
                Heading(tab.Cells["A1:B1"], Teal, 15);
                tab.Row(1).Height = 30;
                GoTo(tab.Cells["C1"], Ranking, Ranking);
                GoTo(tab.Cells["D1"], Summary, "Contents");
                GoTo(tab.Cells["H1"], "Search Scope", "Search scope and limitations");
                if (launch) GoTo(tab.Cells["I1"], Launch, Launch);
                tab.Cells["A2:I2"].Merge = true;
                tab.Cells["A2"].Value = $"{source.Host} · {type} · {dates} · {prior}. " +
                    (gsc?.QueryWarnings.Count > 0 ? "Coverage warning — see Search Scope." : "");
                tab.Cells["A3:I3"].Merge = true;
                tab.Cells["A3"].Value = (rows.Count == 0 ? "No queries. " : "") +
                    (inputs.Brands.Length == 0 ? "Brand list missing. " : "Filter by brand intent. ") +
                    "Lower average position is better. Negative position change means improvement. " +
                    (source.Queries.Any(q => q.Page.Length > 0) ? "Leading URL uses the most in-scope impressions." :
                        "No paired URLs. Use the Search Console API to see observed query and landing page pairs.");
                tab.Cells["A2:I3"].Style.WrapText = true;
                tab.Row(2).Height = tab.Row(3).Height = 32;
                for (int i = 0; i < Columns.Length; i++)
                {
                    tab.Column(i + 1).Width = Columns[i].Width;
                    tab.Cells[4, i + 1].Value = Columns[i].Title;
                }
                return tab;
            }

            void Finish()
            {
                if (row > 4)
                {
                    foreach (var column in new[] { 6, 22 }) sheet.Cells[5, column, row, column].Style.Numberformat.Format = "0.00%";
                    foreach (var column in new[] { 7, 12, 13, 18 }) sheet.Cells[5, column, row, column].Style.Numberformat.Format = "0.00";
                }
                Table(sheet, 4, row, Columns.Length, 1);
            }
        }
        if (inputs.Profile == AnalysisProfile.Full)
            SimulationSheets.Write(package, run, inputs, limit);
        if (!launch) return;
        var priority = inputs.PriorityUrls.Length == 0
            ? sites.Where(s => !s.CanBeDirectory && !s.StatusHolds.Any(h => h is "Inactive" or "Closed")
                    && NeighborhoodInputs.Internal(run, s.Url) && (s.Eligible || s.LocationId != null ||
                        s.Address.Length > 0 || run.Visibility?.StoreUrls.Contains(s.Url) == true))
                .Select(s => s.Url).Distinct().ToArray() : inputs.PriorityUrls;
        ExcelReport.Add(package, Launch, LaunchChecks.Build(run, inputs.Baseline, inputs.Redirects, priority),
            "No launch checks available.", limit);
        sheets.MoveAfter(Launch, planning ? Targets : "Negative Signals");
        foreach (var tab in sheets.Where(s => s.Name.StartsWith(Launch, StringComparison.Ordinal)))
            for (var i = 2; i <= tab.Dimension.End.Row; i++) tab.Row(i).Height = 96;
    }
}
