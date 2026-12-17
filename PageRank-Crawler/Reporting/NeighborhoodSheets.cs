using OfficeOpenXml;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class NeighborhoodSheets
{
    private const string Areas = "Neighborhoods", Detail = "Nearby Stores";
    private const int Header = 4;

    internal static void Write(ExcelPackage package, IReadOnlyList<NeighborhoodPlan> plans)
    {
        if (plans.Count == 0) return;
        var summary = Start(package, Areas,
            "Review each area before publishing. Check driving access and operating status. Distances are straight-line miles.",
            ("Neighborhood", 23), ("Decision", 14), ("Evidence", 17), ("Why", 45), ("Market", 23),
            ("Within 2 mi", 14), ("Radius (mi)", 14), ("Candidates", 14), ("Shortfall", 13), ("Held pages", 14),
            ("Shared stores by area ID", 32), ("Search demand", 52), ("Parent URL", 46),
            ("Current coverage", 50), ("Verified difference and source", 44), ("Automatic", 14),
            ("Manual", 12), ("Area ID", 29), ("Latitude", 16), ("Longitude", 16), ("Point source", 49),
            ("As of", 16), ("Point conflict", 14));
        var detail = Start(package, Detail,
            "Filter by area ID. Each source and destination pair has one row. Review holds separately within five miles.",
            ("Neighborhood", 23), ("Return", 17), ("Selection", 19), ("Miles", 13), ("Brand", 27),
            ("Address", 33), ("Suggested anchor", 40), ("Link", 16), ("Source URL", 49),
            ("Destination URL", 49), ("Link evidence or hold", 48), ("Store ID", 40), ("Area ID", 29),
            ("Store source", 34), ("Observed at", 26));
        int row = Header, evidence = Header;
        foreach (var plan in plans)
        {
            var a = plan.Area;
            var s = plan.Selection;
            var local = plan.Local;
            var shared = plan.Overlap.Select(o => $"{o.Key} ({o.Value})");
            Values(summary, ++row, a.Name, plan.Decision, null, plan.Rationale, $"{a.City}, {a.Region}, {a.Country}",
                s.WithinTwo, s.RadiusMiles, s.Candidates.Count, 3 - s.Candidates.Count, s.Held.Count,
                plan.Overlap.Count > 0 ? string.Join("\n", shared) : "None", plan.Demand, plan.ParentUrl,
                plan.Coverage.Length > 0 ? plan.Coverage : "No confirmed match",
                local == null ? "None supplied" : $"{local.Difference}\n{local.Source} ({local.AsOf:yyyy-MM-dd})\nProposed parent {local.ParentUrl}",
                plan.Automatic, plan.Manual, a.Id, a.Latitude, a.Longitude, a.Source, a.AsOf.ToString("yyyy-MM-dd"), a.CoordinateConflict);
            summary.Cells[row, 7].Style.Numberformat.Format = "0.00";
            summary.Cells[row, 2].Style.Font.Bold = true;
            summary.Cells[row, 2].Style.Font.Color.SetColor(plan.Decision == "Defer" ? Amber : Teal);
            summary.Row(row).Height = 140;
            Link(summary, row, 3, detail, row - Header, "See stores");

            void Destination(string selection, StoreSite? site, double? miles, StoreLink? link)
            {
                Values(detail, ++evidence, a.Name, null, selection, miles, site?.Brand, site?.Address, link?.Anchor,
                    link?.Status, link?.From, site?.Url, link?.Evidence ?? site?.Reason ?? "No stores within five miles.",
                    site?.Id, a.Id, site?.Source, site?.ObservedAt?.ToString("O"));
                detail.Cells[evidence, 4].Style.Numberformat.Format = "0.00";
                detail.Row(evidence).Height = 90;
                Link(detail, evidence, 2, summary, row - Header, "See decision");
            }

            foreach (var (site, miles) in s.Candidates)
                foreach (var link in plan.Links.Where(l => l.To == site.Url))
                    Destination(miles > 2 ? "Beyond 2 mi" : "Within 2 mi", site, miles, link);
            foreach (var (site, miles) in s.Held) Destination("Hold", site, miles, null);
            if (s.Candidates.Count + s.Held.Count == 0) Destination("No candidates", null, null, null);
        }
        Table(summary, Header, row, summary.Dimension.End.Column, 2);
        Table(detail, Header, evidence, detail.Dimension.End.Column, 2);
    }

    private static ExcelWorksheet Start(ExcelPackage package, string name, string note,
        params (string Label, int Width)[] columns)
    {
        var sheet = package.Workbook.Worksheets.Add(name);
        sheet.TabColor = name == Areas ? Teal : Navy;
        sheet.Cells["A1:B1"].Merge = true;
        sheet.Cells["A1"].Value = name;
        Heading(sheet.Cells["A1:B1"], sheet.TabColor, 15);
        sheet.Row(1).Height = 32;
        sheet.Cells["A2:E2"].Merge = sheet.Cells["A3:E3"].Merge = true;
        sheet.Cells["A2"].Value = note;
        sheet.Cells["A3"].Value = "If a destination is hidden, clear filters and find the area ID.";
        sheet.Cells["A2:E3"].Style.WrapText = true;
        sheet.Row(2).Height = 34;
        sheet.Row(3).Height = 24;
        for (int i = 0; i < columns.Length; i++)
        {
            sheet.Column(i + 1).Width = columns[i].Width;
            sheet.Cells[Header, i + 1].Value = columns[i].Label;
        }
        sheet.Cells[Header, columns.Length + 1].Value = "Area key";
        sheet.Column(columns.Length + 1).Hidden = true;
        return sheet;
    }

    // Use a numeric key per unique area ID. MATCH otherwise interprets wildcards and ignores case.
    private static void Link(ExcelWorksheet sheet, int row, int column, ExcelWorksheet target, int key, string label)
    {
        var sourceColumn = sheet.Dimension.End.Column;
        sheet.Cells[row, sourceColumn].Value = key;
        var from = ExcelCellAddress.GetColumnLetter(sourceColumn);
        var to = ExcelCellAddress.GetColumnLetter(target.Dimension.End.Column);
        var cell = sheet.Cells[row, column];
        var match = $"MATCH(INDEX(${from}:${from},ROW()),'{target.Name}'!${to}:${to},0)";
        cell.Formula = $"HYPERLINK(\"#'{target.Name}'!A\"&{match},\"{label}\")";
        cell.Style.Font.UnderLine = true;
        cell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(0, 85, 155));
    }

    private static void Values(ExcelWorksheet sheet, int row, params object?[] values)
    {
        for (int i = 0; i < values.Length; i++) sheet.Cells[row, i + 1].Value = values[i];
    }
}
