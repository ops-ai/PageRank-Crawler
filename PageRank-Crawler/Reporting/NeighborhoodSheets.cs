using OfficeOpenXml;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class NeighborhoodSheets
{
    private const string Areas = "Neighborhoods", Detail = "Nearby Stores", Queries = "Neighborhood Queries";
    private const int Header = 4;

    internal static void Write(ExcelPackage package, IReadOnlyList<NeighborhoodPlan> plans, int limit = MaxDataRows)
    {
        if (plans.Count == 0) return;
        var hasQueries = plans.Any(p => p.Queries.Count > 0);
        var summaries = new Section(limit, index => Start(package, Part(Areas, index),
            "Review each area before publishing. Check driving access and operating status. Distances are straight-line miles.",
            ("Neighborhood", 23), ("Decision", 14), ("Evidence", 17), ("Why", 45), ("Market", 23),
            ("Within 2 mi", 14), ("Radius (mi)", 14), ("Candidates", 14), ("Shortfall", 13), ("Held pages", 14),
            ("Shared stores by area ID", 32), ("Search demand", 52),
            ("Property queries", 18), ("Page queries", 18), ("Parent URL", 46),
            ("Current coverage", 50), ("Verified difference and source", 44), ("Automatic", 14),
            ("Manual", 12), ("Area ID", 29), ("Latitude", 16), ("Longitude", 16), ("Point source", 49),
            ("As of", 16), ("Point conflict", 14)));
        var details = new Section(limit, index => Start(package, Part(Detail, index),
            "Filter by area ID. Each source and destination pair has one row. Review holds separately within five miles.",
            ("Neighborhood", 23), ("Return", 17), ("Selection", 19), ("Miles", 13), ("Brand", 27),
            ("Address", 33), ("Suggested anchor", 40), ("Link", 16), ("Source URL", 49),
            ("Destination URL", 49), ("Link evidence or hold", 48), ("Store ID", 40), ("Area ID", 29),
            ("Store source", 85), ("Observed at", 32)));
        var queryPages = hasQueries ? new Section(limit, index => Start(package, Part(Queries, index),
            "Filter by area ID and scope. Property queries have no attributed page. Saved rows may omit demand.",
            ("Neighborhood", 23), ("Return", 17), ("Scope", 21), ("Query", 42), ("Page URL", 48),
            ("Impressions", 16), ("Clicks", 13), ("CTR", 14), ("Average position", 16), ("Area ID", 29),
            ("Source and window", 49))) : null;
        int areaKey = 0;
        foreach (var plan in plans)
        {
            areaKey++;
            var (summary, row) = summaries.Next();
            if (!hasQueries && row == Header + 1) summary.Column(13).Hidden = summary.Column(14).Hidden = true;
            var a = plan.Area;
            var s = plan.Selection;
            var local = plan.Local;
            var shared = plan.Overlap.Select(o => $"{o.Key} ({o.Value})");
            Values(summary, row, 140, a.Name, plan.Decision, null, plan.Rationale, $"{a.City}, {a.Region}, {a.Country}",
                s.WithinTwo, s.RadiusMiles, s.Candidates.Count, 3 - s.Candidates.Count, s.Held.Count,
                plan.Overlap.Count > 0 ? string.Join("\n", shared) : "None", plan.Demand, null, null, plan.ParentUrl,
                plan.Coverage.Length > 0 ? plan.Coverage : "No confirmed match",
                local == null ? "None supplied" : $"{local.Difference}\n{local.Source} ({local.AsOf:yyyy-MM-dd})\nProposed parent {local.ParentUrl}",
                plan.Automatic, plan.Manual, a.Id, a.Latitude, a.Longitude, a.Source, a.AsOf.ToString("yyyy-MM-dd"), a.CoordinateConflict);
            summary.Cells[row, 7].Style.Numberformat.Format = "0.00";
            summary.Cells[row, 2].Style.Font.Bold = true;
            summary.Cells[row, 2].Style.Font.Color.SetColor(plan.Decision == "Defer" ? Amber : Teal);

            if (queryPages != null)
            {
                var firstByScope = new Dictionary<int, ExcelWorksheet>();
                foreach (var query in plan.Queries)
                {
                    var property = query.Page.Length == 0;
                    var scope = property ? 0 : 1;
                    var (queries, queryRow) = queryPages.Next();
                    firstByScope.TryAdd(scope, queries);
                    Values(queries, queryRow, 76, a.Name, null, property ? "Property only" : "Page attributed",
                        query.Query, query.Page, query.Impressions, query.Clicks, query.Ctr, query.Position, a.Id, plan.QuerySource);
                    queries.Cells[queryRow, 8].Style.Numberformat.Format = "0.00%";
                    Link(queries, queryRow, 2, summary, 2 * areaKey + scope, "See decision");
                }
                foreach (var scope in plan.Queries.GroupBy(q => q.Page.Length == 0 ? 0 : 1))
                    Link(summary, row, 13 + scope.Key, firstByScope[scope.Key], areaKey, $"See rows ({scope.Count()})", scope.Key);
            }

            var firstStore = true;
            void Destination(string selection, StoreSite? site, double? miles, StoreLink? link)
            {
                var (detail, evidence) = details.Next();
                if (firstStore) Link(summary, row, 3, detail, areaKey, "See stores");
                firstStore = false;
                Values(detail, evidence, 90, a.Name, null, selection, miles, site?.Brand, site?.Address, link?.Anchor,
                    link?.Status, link?.From, site?.Url, link?.Evidence ?? site?.Reason ?? "No stores within five miles.",
                    site?.Id, a.Id, site?.Source, site?.ObservedAt?.ToString("O"));
                detail.Cells[evidence, 4].Style.Numberformat.Format = "0.00";
                Link(detail, evidence, 2, summary, areaKey, "See decision");
            }

            foreach (var (site, miles) in s.Candidates)
                foreach (var link in plan.Links.Where(l => l.To == site.Url))
                    Destination(miles > 2 ? "Beyond 2 mi" : "Within 2 mi", site, miles, link);
            foreach (var (site, miles) in s.Held) Destination("Hold", site, miles, null);
            if (s.Candidates.Count + s.Held.Count == 0) Destination("No candidates", null, null, null);
        }
        summaries.Finish();
        details.Finish();
        queryPages?.Finish();
    }

    internal sealed class Section(int limit, Func<int, ExcelWorksheet> create)
    {
        private ExcelWorksheet sheet = create(0);
        private int index;
        private int row = Header;

        internal (ExcelWorksheet Sheet, int Row) Next()
        {
            if (row == Header + limit)
            {
                Finish();
                var next = create(++index);
                GoTo(sheet.Cells["C1"], next.Name, "Next sheet");
                GoTo(next.Cells["E1"], sheet.Name, "Previous sheet");
                sheet = next;
                row = Header;
            }
            return (sheet, ++row);
        }

        internal void Finish() => Table(sheet, Header, row, sheet.Dimension.End.Column, 2);
    }

    private static ExcelWorksheet Start(ExcelPackage package, string name, string note,
        params (string Label, int Width)[] columns) =>
        Start(package, name, note, "Area", name.StartsWith(Areas, StringComparison.Ordinal), columns);

    internal static ExcelWorksheet Start(ExcelPackage package, string name, string note, string key, bool summary,
        params (string Label, int Width)[] columns)
    {
        var sheet = package.Workbook.Worksheets.Add(name);
        sheet.TabColor = summary ? Teal : Navy;
        sheet.Cells["A1:B1"].Merge = true;
        sheet.Cells["A1"].Value = name;
        Heading(sheet.Cells["A1:B1"], sheet.TabColor, 15);
        GoTo(sheet.Cells["D1"], Summary, "Contents");
        sheet.Row(1).Height = 32;
        sheet.Cells["A2:E2"].Merge = sheet.Cells["A3:E3"].Merge = true;
        sheet.Cells["A2"].Value = note;
        sheet.Cells["A3"].Value = key == "City"
            ? "Clear filters to follow links. Match the city, region and country across sheets."
            : "If a destination is hidden, clear filters and find the area ID.";
        sheet.Cells["A2:E3"].Style.WrapText = true;
        sheet.Row(2).Height = 34;
        sheet.Row(3).Height = 24;
        for (int i = 0; i < columns.Length; i++)
        {
            sheet.Column(i + 1).Width = columns[i].Width;
            sheet.Cells[Header, i + 1].Value = columns[i].Label;
        }
        sheet.Cells[Header, columns.Length + 1].Value = key + " key";
        sheet.Column(columns.Length + 1).Hidden = true;
        return sheet;
    }

    // Use a numeric key per unique area ID. MATCH otherwise interprets wildcards and ignores case.
    internal static void Link(ExcelWorksheet sheet, int row, int column, ExcelWorksheet target, int key, string label, int? scope = null)
    {
        var sourceColumn = sheet.Dimension.End.Column;
        sheet.Cells[row, sourceColumn].Value = key;
        var from = ExcelCellAddress.GetColumnLetter(sourceColumn);
        var to = ExcelCellAddress.GetColumnLetter(target.Dimension.End.Column);
        var cell = sheet.Cells[row, column];
        // Query keys encode the area plus one bit for property (0) or page (1) scope.
        var current = $"INDEX(${from}:${from},ROW())";
        if (scope.HasValue) current = $"{current}*2+{scope.Value}";
        if (sheet.Name.StartsWith(Queries, StringComparison.Ordinal)) current = $"INT({current}/2)";
        var match = $"MATCH({current},'{target.Name}'!${to}:${to},0)";
        cell.Formula = $"HYPERLINK(\"#'{target.Name}'!A\"&{match},\"{label}\")";
        cell.Style.Font.UnderLine = true;
        cell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(0, 85, 155));
    }

    internal static void Values(ExcelWorksheet sheet, int row, int minimumHeight, params object?[] values)
    {
        var height = minimumHeight;
        for (int i = 0; i < values.Length; i++)
        {
            sheet.Cells[row, i + 1].Value = values[i];
            if (values[i] is not string { Length: <= 32767 } text) continue;
            var width = sheet.Column(i + 1).Width * 0.78;
            var lines = text.Split('\n').Sum(s => 1 + (int)(s.Length / width));
            height = Math.Max(height, 8 + lines * 16);
        }
        sheet.Row(row).Height = Math.Min(408, height);
    }
}
