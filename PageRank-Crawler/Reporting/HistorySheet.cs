using OfficeOpenXml;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class HistorySheet
{
    internal static void Write(ExcelPackage package, IReadOnlyList<HistoryRow> rows,
        IReadOnlyDictionary<string, string> destinations, int limit)
    {
        var part = 0;
        if (rows.Count == 0) WritePart(package, [], destinations, part);
        foreach (var batch in rows.Chunk(limit)) WritePart(package, batch, destinations, part++);
    }

    private static void WritePart(ExcelPackage package, IReadOnlyList<HistoryRow> rows,
        IReadOnlyDictionary<string, string> destinations, int part)
    {
        var sheet = package.Workbook.Worksheets.Add(Part("Finding History", part));
        sheet.TabColor = Navy;
        string[] headers = ["ID", "Status", "Current evidence", "Previous pages", "Observed pages", "Net change",
            "Unverified", "Added", "Removed", "Check", "Subject", "Last verified", "Verified at (UTC)",
            "Scope note", "Predecessor IDs", "Prior evidence"];
        int[] widths = [24, 17, 22, 14, 14, 12, 42, 42, 42, 29, 42, 17, 32, 48, 24, 65];
        for (var i = 0; i < headers.Length; i++)
        {
            sheet.Column(i + 1).Width = widths[i];
            sheet.Cells[1, i + 1].Value = headers[i];
        }
        var row = 1;
        foreach (var entry in rows)
        {
            var previous = entry.PriorEvidence.Select(e =>
                $"{e.Check} · {e.SourceUrl ?? e.PageUrl ?? e.Subject} · {e.TargetUrl} · {e.Value} · {e.Source} · {e.ObservedAt:O} · {e.Limit}");
            object?[] values = [entry.Id, entry.Status, null, entry.PreviousPages, entry.ObservedPages, entry.NetChange,
                Join(entry.Unverified), Join(entry.Added), Join(entry.Removed), entry.Check, entry.Subject,
                entry.LastVerifiedState, entry.LastVerifiedAt?.UtcDateTime.ToString("O") ?? "Unknown", entry.ScopeNote,
                Join(entry.Predecessors), Join(previous)];
            row++;
            var lines = 2;
            for (var i = 0; i < values.Length; i++)
            {
                sheet.Cells[row, i + 1].Value = values[i];
                if (values[i] is string text)
                    lines = Math.Max(lines, text.Split('\n').Sum(s => 1 + (int)(s.Length / (widths[i] * .8))));
            }
            sheet.Row(row).Height = Math.Min(408, lines * 16 + 8);
            if (entry.HasCurrent)
                Link(sheet.Cells[row, 3], destinations[entry.Id], entry.Id, "View evidence");
        }
        Table(sheet, 1, row, headers.Length, 2);
        if (rows.Count == 0) sheet.Cells["A2"].Value = "No findings to compare.";
    }

    private static string Join(IEnumerable<string> lines) => string.Join("\n", lines);
}
