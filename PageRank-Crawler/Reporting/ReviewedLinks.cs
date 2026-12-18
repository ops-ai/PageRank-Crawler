using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal static class ReviewedLinks
{
    internal static string Export(string workbook, RunSnapshot run)
    {
        ExcelReport.EnsureLicense();
        using var stream = File.OpenRead(workbook);
        using var package = new ExcelPackage(stream);
        var graph = new SimulationGraph(run);
        var edits = new HashSet<LinkEdit>();
        foreach (var sheet in package.Workbook.Worksheets.Where(s => s.Name == SimulationSheets.Opportunities ||
                     s.Name.StartsWith(SimulationSheets.Opportunities + " ", StringComparison.Ordinal)))
        {
            var header = SimulationSheets.Header;
            if (sheet.Cells[header, 1].Text != "Decision" || sheet.Cells[header, 2].Text != "Action" ||
                sheet.Cells[header, 3].Text != "From" || sheet.Cells[header, 4].Text != "To")
                throw new InvalidDataException("Restore the original Link Opportunities columns before export.");
            for (var row = header + 1; row <= sheet.Dimension.End.Row; row++)
            {
                string Read(int col)
                {
                    var cell = sheet.Cells[row, col];
                    if (!string.IsNullOrEmpty(cell.Formula)) throw new InvalidDataException("Use plain values for review.");
                    return cell.Value?.ToString() ?? "";
                }
                var decision = Read(1).Trim().ToLowerInvariant();
                if (decision is "" or "pending" or "reject") continue;
                if (decision != "accept") throw new InvalidDataException("Choose Accept, Reject or Pending.");
                if (Read(23) != run.CrawledAt.ToString("O") || Read(24) != run.StartUrl)
                    throw new InvalidDataException("Choose the crawl snapshot used for this workbook.");
                var edit = new LinkEdit(Read(2), Read(3), Read(4));
                if (graph.Problem(edit) != null || !graph.Before.Depth.ContainsKey(edit.From))
                    throw new InvalidDataException($"Invalid accepted edit in {sheet.Name}, row {row}.");
                edits.Add(edit);
            }
        }
        if (edits.Count == 0) throw new InvalidDataException("Mark at least one Link Opportunities row Accept.");
        var path = Path.ChangeExtension(workbook, ".reviewed.csv");
        using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
        writer.WriteLine("action,from,to");
        foreach (var edit in edits.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal))
            writer.WriteLine($"{edit.Action},\"{edit.From}\",\"{edit.To}\"");
        return path;
    }
}
