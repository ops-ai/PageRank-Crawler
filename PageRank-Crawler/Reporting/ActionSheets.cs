using System.Drawing;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class ActionSheets
{
    private const int Header = 4;

    internal static Dictionary<string, string> Write(ExcelPackage package, IReadOnlyList<RankedFinding> findings,
        int limit = MaxDataRows, IReadOnlyList<NegativeSignal>? signals = null)
    {
        var ratings = signals?.ToDictionary(s => s.Finding.Id);
        var lists = findings.ToLookup(r => r.Finding.List);
        var fixes = lists[WorkList.Fix].ToArray();
        var reviews = lists[WorkList.Review].ToArray();
        var destinations = new Dictionary<string, string>();
        var decisions = new Dictionary<string, string>();
        long offset = 0;
        foreach (var item in findings)
        {
            destinations[item.Finding.Id] = Part(WorkbookNavigation.Evidence, (int)(offset / limit));
            offset += item.Finding.Evidence.Count;
        }

        ExcelWorksheet Fixes(int index) => Start(package, Part(Fix, index), Teal, fixes.Length == 0
            ? "No confirmed repairs in this snapshot. Check Needs Review and crawl coverage."
            : $"{fixes.Length} confirmed repairs. Start with the highest impact and verify the destination before editing.",
            ("Impact", 13), ("What to fix", 43), ("Why it matters", 43), ("Pages to edit", 20),
            ("Evidence", 19), ("ID", 24), ("Occurrences", 17), ("Suggested replacement", 43),
            ("Confidence", 21), ("Match evidence", 48));

        ExcelWorksheet Reviews(int index) => Start(package, Part(Review, index), Amber, reviews.Length == 0
            ? "No decisions await review in this snapshot. Check crawl coverage for missing inputs."
            : $"{reviews.Length} decisions. Confirm intent with the owner before making changes.",
            ("Observation", 36), ("Question to resolve", 34), ("Observed reach", 38), ("Pages", 18),
            ("Evidence", 19), ("ID", 24), ("Occurrences", 17));

        ExcelWorksheet Pages(int index) => Start(package, Part(WorkbookNavigation.Evidence, index), Navy, findings.Count == 0
            ? "No evidence rows because neither list has findings. See Crawl Summary for coverage."
            : "Filter by ID for every observation in a group or by source URL for all edits on a page.",
            ("ID", 24), ("Return", 24), ("Source URL", 47), ("Target URL", 47),
            ("Link text", 26), ("Observation", 34), ("Occurrences", 17), ("Suggested replacement", 43),
            ("Confidence", 21), ("Match evidence", 48), ("Verification", 40), ("Region", 18),
            ("Subject", 40), ("Check", 29), ("Source", 32), ("Observed at", 32), ("Limitation", 38),
            ("Surface", 25), ("Outcome", 25), ("Citation", 42), ("Signal severity", 18), ("Signal confidence", 20), ("Reach trend", 19));
        var first = Fixes(0);
        var review = Reviews(0);
        var pages = Pages(0);
        package.Workbook.Worksheets.Add(Summary);

        void WriteList(RankedFinding[] items, ExcelWorksheet initial, Func<int, ExcelWorksheet> create,
            string other, int otherCount)
        {
            int part = 0;
            var current = initial;
            do
            {
                var batch = items.Skip(part * limit).Take(limit).ToArray();
                GoTo(current.Cells["C1"], other, $"{other} ({otherCount})");
                Decisions(current, batch, destinations);
                foreach (var item in batch) decisions[item.Finding.Id] = current.Name;
                if (++part * (long)limit >= items.Length) break;
                GoTo(current.Cells["E1"], Part(initial.Name, part), "Next sheet");
                current = create(part);
            } while (true);
        }

        WriteList(fixes, first, Fixes, Review, reviews.Length);
        WriteList(reviews, review, Reviews, Fix, fixes.Length);
        var pageIndex = 0;
        GoTo(pages.Cells["C1"], Fix, Fix);
        var row = Header;
        foreach (var ranked in findings)
        {
            var finding = ranked.Finding;
            var list = decisions[finding.Id];
            var signal = ratings?.GetValueOrDefault(finding.Id);
            foreach (var e in finding.Evidence)
            {
                if (row == Header + limit)
                {
                    Table(pages, Header, row, pages.Dimension.End.Column, 2);
                    GoTo(pages.Cells["E1"], Part(WorkbookNavigation.Evidence, ++pageIndex), "Next evidence");
                    pages = Pages(pageIndex);
                    GoTo(pages.Cells["C1"], Fix, Fix);
                    row = Header;
                }
                Link(pages.Cells[++row, 2], list, finding.Id, "Back to " + list);
                Values(pages, row, 3, e.SourceUrl ?? e.PageUrl, e.TargetUrl, e.AnchorText, e.Value, e.Occurrences);
                Candidates(pages, row, ranked);
                Values(pages, row, 11, ranked.Verification, e.Region, e.Subject, e.Check, e.Source,
                    e.ObservedAt?.ToString("O") ?? "Unknown", e.Limit, e.Surface, e.Outcome, e.Citation,
                    signal?.Severity, signal?.Confidence, signal?.Trend);
            }
        }
        Table(pages, Header, row, pages.Dimension.End.Column, 2);
        package.Workbook.View.ActiveTab = 0;
        first.View.TabSelected = true;
        return destinations;
    }

    private static ExcelWorksheet Start(ExcelPackage package, string name, Color color, string description,
        params (string Label, int Width)[] columns)
    {
        var sheet = package.Workbook.Worksheets.Add(name);
        sheet.TabColor = color;
        sheet.Cells["A1:B1"].Merge = true;
        sheet.Cells["A1"].Value = name;
        Heading(sheet.Cells["A1:B1"], color, 15);
        GoTo(sheet.Cells["D1"], Summary, "Contents");
        sheet.Row(1).Height = 32;
        sheet.Cells["A2:D2"].Merge = true;
        sheet.Cells["A2"].Value = description;
        sheet.Cells["A2"].Style.Font.Bold = true;
        sheet.Cells["A3:D3"].Merge = true;
        sheet.Cells["A3"].Value = "If a link leads to a hidden row, clear filters on the destination sheet and find the ID.";
        sheet.Cells["A2:D3"].Style.WrapText = true;
        sheet.Cells["A2:D3"].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
        sheet.Row(2).Height = 32;
        sheet.Row(3).Height = 24;
        for (var i = 0; i < columns.Length; i++)
        {
            sheet.Column(i + 1).Width = columns[i].Width;
            sheet.Cells[Header, i + 1].Value = columns[i].Label;
        }
        return sheet;
    }

    private static void Decisions(ExcelWorksheet sheet, IReadOnlyList<RankedFinding> items,
        Dictionary<string, string> destinations)
    {
        var row = Header;
        foreach (var ranked in items)
        {
            row++;
            var finding = ranked.Finding;
            var fix = finding.List == WorkList.Fix;
            var broken = finding.Family == "error-with-inbound-links";
            if (fix)
            {
                var action = $"{finding.Action}\n{finding.Subject}";
                if (broken)
                {
                    if (finding.PageCount > 0) action = $"{finding.Evidence[0].Value} · {action}";
                    action += $"\n{ranked.Verification}";
                    if (finding.PageCount == 0) action += "\nNo source links saved. Recheck the referring pages.";
                }
                Values(sheet, row, 1, ranked.Impact, action, ranked.Explanation);
                sheet.Cells[row, 1].Style.Font.Bold = true;
                Candidates(sheet, row, ranked);
            }
            else
            {
                var observation = $"{finding.Reason}\n{finding.Subject}";
                var question = finding.Action.Contains('?') ? finding.Action
                    : $"Does this need a change?\n{finding.Action}";
                var reach = ranked.Explanation.StartsWith(finding.Reason, StringComparison.Ordinal)
                    ? ranked.Explanation[finding.Reason.Length..].TrimStart() : ranked.Explanation;
                Values(sheet, row, 1, observation, question, reach);
            }
            Values(sheet, row, 4, finding.PageCount);
            Link(sheet.Cells[row, 5], destinations[finding.Id], finding.Id, broken ? "View links" : "View pages");
            Values(sheet, row, 7, finding.Evidence.Sum(e => (long)e.Occurrences));
        }
        Table(sheet, Header, row, sheet.Dimension.End.Column);
    }

    private static void Candidates(ExcelWorksheet sheet, int row, RankedFinding ranked)
    {
        if (ranked.Candidates.Count == 0) return;
        // Keep alternatives in the same order without multiplying occurrence counts.
        Values(sheet, row, 8, string.Join("\n", ranked.Candidates.Select(c => c.Url)),
            string.Join("\n", ranked.Candidates.Select(c => c.Label)),
            string.Join("\n", ranked.Candidates.Select(c => c.Reason)));
    }

    private static void Values(ExcelWorksheet sheet, int row, int column, params object?[] values)
    {
        var lines = 2;
        foreach (var value in values)
        {
            sheet.Cells[row, column].Value = value;
            if (value is string text)
            {
                var width = sheet.Column(column).Width * 0.78;
                lines = Math.Max(lines, text.Split('\n').Sum(line => Math.Max(1, (int)Math.Ceiling(line.Length / width))));
            }
            column++;
        }
        sheet.Row(row).Height = Math.Max(sheet.Row(row).Height, Math.Min(408, 8 + lines * 16));
    }
}
