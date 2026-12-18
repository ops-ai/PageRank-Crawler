using OfficeOpenXml;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class NeighborhoodSheets
{
    private const string Areas = "Neighborhoods", Detail = "Nearby Stores";
    private const int Header = 4;

    internal static void Write(ExcelPackage package, IReadOnlyList<NeighborhoodPlan> plans, int limit = MaxDataRows)
    {
        var names = plans.GroupBy(p => p.Area.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select(plan => (plan.Area.Id, Label:
                !plan.Area.Id.StartsWith("overture:", StringComparison.Ordinal) ? $"{plan.Area.Name} [{plan.Area.Id}]" :
                    group.Count() == 1 ? plan.Area.Name : $"{plan.Area.Name}, {plan.Area.City} {plan.Area.Region}")))
            .ToDictionary(p => p.Id, p => p.Label);
        var queryPages = new QuerySection(package, limit, city: false);
        var summaries = new Section(limit, index => Start(package, Part(Areas, index),
            plans.Count == 0 ? "No matching areas. Check the discovery notes in Crawl Summary and verify location coordinates."
                : "Distances are straight-line miles. Verify access and hours. Suggested keywords are ideas. Keep GSC property and page counts separate.",
            ("Neighborhood", 23), ("Decision", 17), ("Evidence", 17), ("Opportunity", 18),
            ("Target keywords", 31), ("Suggested keywords", 53), ("Market", 25), ("Candidates", 15),
            ("Nearest location", 45), ("Miles", 13), ("Suggested URL", 46), ("Search demand", 52),
            ("Property queries", 19), ("Page queries", 19), ("Current coverage", 50),
            ("Competing neighborhoods", 56), ("Discovery source", 65), ("Why", 45), ("Parent URL", 46), ("Area ID", 29),
            ("Within 2 mi", 14), ("Radius (mi)", 14), ("Shortfall", 13), ("Held pages", 14),
            ("Verified difference and source", 44), ("Automatic", 14), ("Manual", 12),
            ("Latitude", 16), ("Longitude", 16), ("As of", 16), ("Point conflict", 14)));
        if (plans.Count == 0)
        {
            summaries.Finish();
            return;
        }
        var details = new Section(limit, index => Start(package, Part(Detail, index),
            "Filter by area ID. Each source and destination pair has one row. Check held pages separately.",
            ("Neighborhood", 23), ("Return", 17), ("Selection", 19), ("Miles", 13), ("Brand", 27),
            ("Address", 33), ("Suggested anchor", 40), ("Link", 16), ("Source URL", 49),
            ("Destination URL", 49), ("Link evidence or hold", 48), ("Store ID", 40), ("Area ID", 29),
            ("Store source", 85), ("Observed at", 32)));
        int areaKey = 0;
        foreach (var plan in plans.OrderBy(p => Priority(p.Intent)).ThenBy(p => p.Decision == "Defer"))
        {
            areaKey++;
            var (summary, row) = summaries.Next();
            var a = plan.Area;
            var s = plan.Selection;
            var local = plan.Local;
            var intent = plan.Intent;
            var (nearest, nearestMiles) = s.Candidates.FirstOrDefault();
            // Large markets can have hundreds of overlapping areas. Keep the strongest
            // matches visible and leave the full store-to-area mapping in Nearby Stores.
            var shared = plan.Overlap.OrderByDescending(o => o.Value).Take(5)
                .Select(o => $"{names[o.Key]} ({o.Value})");
            var competition = plan.Overlap.Count == 0 ? "None" : string.Join(", ", shared);
            if (plan.Overlap.Count > 5)
                competition += $"\n+{plan.Overlap.Count - 5} more. Filter Nearby Stores by Store ID.";
            Values(summary, row, 140, a.Name, plan.Decision, null, intent.Opportunity, Terms(intent.Targets),
                Suggestions(intent.Suggestions), $"{a.City}, {a.Region}, {a.Country}", s.Candidates.Count,
                nearest == null ? null : $"{nearest.Brand} {nearest.Address}\n{nearest.Url}".Trim(),
                nearest == null ? null : nearestMiles, intent.SuggestedUrl, plan.Demand, null, null,
                plan.Coverage.Length > 0 ? plan.Coverage : "No confirmed match",
                competition, a.Source, plan.Rationale, plan.ParentUrl, a.Id,
                s.WithinTwo, s.RadiusMiles, s.LocationCount - s.Candidates.Count, s.Held.Count,
                local == null ? "None supplied" : $"{local.Difference}\n{local.Source} ({local.AsOf:yyyy-MM-dd})\nProposed parent {local.ParentUrl}",
                plan.Automatic, plan.Manual, a.Latitude, a.Longitude, a.AsOf.ToString("yyyy-MM-dd"), a.CoordinateConflict);
            summary.Cells[row, 10].Style.Numberformat.Format = "0.00";
            summary.Cells[row, 22].Style.Numberformat.Format = "0.00";
            summary.Cells[row, 2].Style.Font.Bold = true;
            summary.Cells[row, 2].Style.Font.Color.SetColor(plan.Decision is "Defer" or "Consolidate" ? Amber : Teal);
            summary.Cells[row, 4].Style.Font.Bold = true;
            queryPages.Write(summary, row, areaKey, a.Name, a.Id, plan.Queries, plan.QuerySource);

            var firstStore = true;
            void Destination(string selection, StoreSite? site, double? miles, StoreLink? link)
            {
                var (detail, evidence) = details.Next();
                if (firstStore) Link(summary, row, 3, detail, areaKey, "See stores");
                firstStore = false;
                Values(detail, evidence, 90, a.Name, null, selection, miles, site?.Brand, site?.Address, link?.Anchor,
                    link?.Status, link?.From, site?.Url, link?.Evidence ?? site?.Reason ?? $"No stores within {s.MaxRadiusMiles:g} miles.",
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
        queryPages.Finish();
    }

    internal static int Priority(LocalIntentEvidence intent) => intent.Opportunity switch
    {
        "High" => 0, "Medium" => 1, _ => 2
    };

    internal static string Suggestions(string[]? terms)
    {
        if (terms == null) return "";
        int shown = 0, lines = 0;
        while (shown < Math.Min(5, terms.Length))
        {
            lines += 1 + terms[shown].Length / 41;
            if (shown > 0 && lines > 9) break;
            shown++;
        }
        return shown < terms.Length ? $"{Terms(terms[..shown])}\n+{terms.Length - shown} more" : Terms(terms);
    }

    internal static string Terms(string[]? terms) => string.Join("\n", terms ?? []);

    // The two summaries share links in M:N and a trailing block of sortable GSC metrics.
    internal sealed class QuerySection(ExcelPackage package, int limit, bool city)
    {
        private Section? pages;

        internal void Write(ExcelWorksheet summary, int row, int key, string place, string id,
            IReadOnlyList<GscQueryRow> rows, string source)
        {
            if (rows.Count == 0) return;
            pages ??= new Section(limit, index => Start(package, Part(city ? "City Queries" : "Neighborhood Queries", index),
                "Compare property and page rows separately. Property queries have no attributed page. Saved rows may omit demand.",
                city ? "City" : "Area", false,
                (city ? "City" : "Neighborhood", 23), ("Return", 17), ("Scope", 21), ("Query", 42), ("Page URL", 48),
                ("Impressions", 16), ("Clicks", 13), ("CTR", 14), ("Average position", 20),
                (city ? "Market" : "Area ID", 29), ("Source and window", 49)));
            var firstByScope = new Dictionary<int, ExcelWorksheet>();
            foreach (var query in rows)
            {
                var scope = query.Page.Length == 0 ? 0 : 1;
                var (queries, detail) = pages.Next();
                firstByScope.TryAdd(scope, queries);
                Values(queries, detail, 76, place, null, scope == 0 ? "Property only" : "Page attributed",
                    query.Query, query.Page, query.Impressions, query.Clicks, query.Ctr,
                    query.Position > 0 ? query.Position : null, id, source);
                queries.Cells[detail, 8].Style.Numberformat.Format = "0.00%";
                queries.Cells[detail, 9].Style.Numberformat.Format = "0.00";
                Link(queries, detail, 2, summary, 2 * key + scope, city ? "See city" : "See decision", queryReturn: true);
            }
            foreach (var scope in rows.GroupBy(q => q.Page.Length == 0 ? 0 : 1))
            {
                Link(summary, row, 13 + scope.Key, firstByScope[scope.Key], key, $"See rows ({scope.Count()})", scope.Key);
                var column = summary.Dimension.End.Column - 6 + scope.Key * 3;
                var impressions = scope.Sum(q => q.Impressions);
                summary.Cells[row, column].Value = impressions;
                summary.Cells[row, column + 1].Value = scope.Sum(q => q.Clicks);
                // A missing rank in a contributing row makes the weighted average unknown.
                if (impressions > 0 && scope.All(q => q.Impressions == 0 || q.Position > 0))
                {
                    summary.Cells[row, column + 2].Value = scope.Sum(q => q.Impressions * q.Position) / impressions;
                    summary.Cells[row, column + 2].Style.Numberformat.Format = "0.00";
                }
            }
        }

        internal void Finish() => pages?.Finish();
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
        sheet.Row(2).Height = 48;
        sheet.Row(3).Height = 32;
        if (summary)
            columns = [.. columns, ("Property impressions", 22), ("Property clicks", 18), ("Property avg. position", 24),
                ("Page impressions", 22), ("Page clicks", 18), ("Page avg. position", 24)];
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
    internal static void Link(ExcelWorksheet sheet, int row, int column, ExcelWorksheet target, int key, string label, int? scope = null, bool queryReturn = false)
    {
        var sourceColumn = sheet.Dimension.End.Column;
        sheet.Cells[row, sourceColumn].Value = key;
        var from = ExcelCellAddress.GetColumnLetter(sourceColumn);
        var to = ExcelCellAddress.GetColumnLetter(target.Dimension.End.Column);
        var cell = sheet.Cells[row, column];
        // Query keys encode the area plus one bit for property (0) or page (1) scope.
        var current = $"INDEX(${from}:${from},ROW())";
        if (scope.HasValue) current = $"{current}*2+{scope.Value}";
        if (queryReturn) current = $"INT({current}/2)";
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
