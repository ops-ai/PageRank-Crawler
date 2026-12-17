using System.Drawing;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using OfficeOpenXml.Table;

namespace PageRank_Crawler.Reporting;

internal static class WorkbookNavigation
{
    internal const string Fix = "Fix First", Review = "Needs Review", Evidence = "Affected Pages", Summary = "Crawl Summary";
    internal static readonly Color Teal = Color.FromArgb(11, 102, 100);
    internal static readonly Color Navy = Color.FromArgb(30, 61, 91);
    internal static readonly Color Amber = Color.FromArgb(143, 74, 10);

    internal const int MaxDataRows = 1048576 - 4;
    internal static string Part(string name, int index) => index == 0 ? name : $"{name} {index + 1}";

    // Use the ID on the current row, even if Excel sorts without rewriting formula references.
    internal static void Link(ExcelRange cell, string sheetName, string findingId, string label, string? targetColumn = null)
    {
        static string IdColumn(string name) =>
            name.StartsWith(Fix, StringComparison.Ordinal) || name.StartsWith(Review, StringComparison.Ordinal) ? "F" : "A";

        var source = IdColumn(cell.Worksheet.Name);
        var target = targetColumn ?? IdColumn(sheetName);
        cell.Worksheet.Cells[source + cell.Start.Row].Value = findingId;
        var match = $"MATCH(INDEX(${source}:${source},ROW()),'{sheetName}'!${target}:${target},0)";
        cell.Formula = $"HYPERLINK(\"#'{sheetName}'!{targetColumn ?? "A"}\"&{match},\"{label.Replace("\"", "\"\"")}\")";
        StyleLink(cell);
    }

    internal static void GoTo(ExcelRange cell, string sheet, string label)
    {
        cell.Value = label;
        cell.Hyperlink = new ExcelHyperLink($"'{sheet.Replace("'", "''")}'!A1", label);
        StyleLink(cell);
    }

    private static void StyleLink(ExcelRange cell)
    {
        cell.Style.Font.UnderLine = true;
        cell.Style.Font.Color.SetColor(Color.FromArgb(0, 85, 155));
    }

    internal static void Heading(ExcelRange range, Color color, int size = 11)
    {
        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
        range.Style.Fill.BackgroundColor.SetColor(color);
        range.Style.Font.Color.SetColor(Color.White);
        range.Style.Font.Bold = true;
        range.Style.Font.Size = size;
        range.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
    }

    internal static void Table(ExcelWorksheet sheet, int header, int last, int columns, int freezeColumns = 0)
    {
        sheet.View.ShowGridLines = false;
        sheet.View.ZoomScale = 100;
        sheet.View.FreezePanes(header + 1, freezeColumns + 1);
        sheet.Row(header).Height = 34;
        var range = sheet.Cells[header, 1, last, columns];
        range.Style.WrapText = true;
        range.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
        if (last > header)
        {
            // Excel sorts cell values, leaving explicit row heights in place.
            var height = Enumerable.Range(header + 1, last - header).Max(i => sheet.Row(i).Height);
            for (int i = header + 1; i <= last; i++) sheet.Row(i).Height = height;
            var table = sheet.Tables.Add(range, null);
            table.TableStyle = TableStyles.Light9;
            table.ShowRowStripes = true;
        }
        Heading(sheet.Cells[header, 1, header, columns], sheet.TabColor);
    }

    // Called once after all conditional sheets exist. The worksheet order is the contents order.
    internal static void Contents(ExcelWorksheet summary, ExcelWorksheets sheets)
    {
        summary.InsertRow(3, ContentRows(sheets));
        var index = 0;
        foreach (var sheet in sheets)
        {
            if (sheet == summary) continue;
            var row = 3 + index / 3;
            GoTo(summary.Cells[row, 1 + index % 3], sheet.Name, sheet.Name);
            summary.Row(row).Height = 21;
            index++;
            if (sheet.Cells["D1"].Hyperlink != null) continue;
            var column = sheet.Dimension.End.Column + 1;
            sheet.Column(column).Width = 16;
            GoTo(sheet.Cells[1, column], Summary, "Contents");
        }
    }

    internal static int ContentRows(ExcelWorksheets sheets) => (sheets.Count - 1 + 2) / 3;
}
