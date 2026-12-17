using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class ActionSheetTests
{
    [Fact]
    public void Finding_round_trip_survives_row_reordering()
    {
        var run = Login();
        var target = Site + "/privacy-policy";
        run.Pages.Add(new() { Url = Site + "/privacy-notice", StatusCode = 200 });
        foreach (var url in new[] { target, Site + "/closed" })
        {
            run.Pages.Add(new() { Url = url, StatusCode = 404 });
            run.Issues.Add(new() { Code = "error-with-inbound-links", Url = url });
        }
        run.Links = [
            new() { From = Site, To = target, AnchorText = "@Policy", Count = 2 },
            new() { From = Site + "/b", To = target },
            new() { From = Site + "/B", To = target },
            new() { From = Site, To = Site + "/closed" }
        ];
        using var package = Export(run);
        var sheets = package.Workbook.Worksheets;
        var names = sheets.Select(s => s.Name);
        Assert.Equal(new[] { "Fix First", "Needs Review", "Affected Pages", "Crawl Summary" }, names.Take(4).ToArray());
        Assert.Equal(0, package.Workbook.View.ActiveTab);
        foreach (var sheet in sheets.Take(3))
        {
            Assert.True(sheet.Tables[0].ShowFilter);
            Assert.Equal(4d, sheet.View.PaneSettings.YSplit);
            Assert.True(sheet.Cells["A5"].Style.WrapText);
            Assert.Contains("clear", sheet.Cells["A3"].Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ID", sheet.Cells["A3"].Text);
            Assert.InRange(sheet.Row(5).Height, 30, 409);
        }

        var fixes = sheets["Fix First"];
        var review = sheets["Needs Review"];
        var pages = sheets["Affected Pages"];
        Assert.Equal("3", fixes.Cells["D5"].Text);
        Assert.Equal("4", fixes.Cells["G5"].Text);
        Assert.Contains(target, fixes.Cells["B5"].Text);
        Assert.Contains("HTTP 404", fixes.Cells["B5"].Text);
        Assert.Contains("privacy-notice", fixes.Cells["H5"].Text);
        Assert.Contains("HTTP 200", fixes.Cells["J5"].Text);
        Assert.Contains("content owner", fixes.Cells["B5"].Text);
        Assert.Contains("Search traffic unknown", fixes.Cells["C5"].Text);
        Assert.Equal("6", review.Cells["D5"].Text);
        Assert.Equal("12", review.Cells["G5"].Text);
        Assert.Contains("Login", review.Cells["A5"].Text);
        Assert.Contains("?", review.Cells["B5"].Text);
        Assert.Equal("HTTP 404", pages.Cells["F5"].Text);
        Assert.Equal(Site + "/privacy-notice", pages.Cells["H5"].Text);
        Assert.Equal("Verify policy", pages.Cells["I5"].Text);
        Assert.Equal(3, pages.Cells["C5:C7"].Select(c => c.Text).Distinct().Count());
        var id = fixes.Cells["F5"].Text;
        Assert.StartsWith("SEO-", id);
        Assert.All(pages.Cells["A5:A7"], c => Assert.Equal(id, c.Text));
        Assert.Equal(20, pages.Tables[0].Address.End.Row);

        // Move the decisions and evidence independently. Evaluate the formula's lookup
        // in the actual row, including a hidden target, without launching Excel.
        Body(fixes).Sort(3);
        Body(pages).Sort(3);
        Assert.Equal(id, fixes.Cells["F6"].Text);
        pages.Row(5).Hidden = true;
        foreach (var list in new[] { fixes, review })
            foreach (var link in Body(list).Where(c => c.Start.Column == 5))
                CheckLink(list.Cells[link.Address], "F", pages, "A");
        foreach (var link in Body(pages).Where(c => c.Start.Column == 2))
        {
            var list = pages.Cells[link.Start.Row, 1].Text == review.Cells["F5"].Text ? review : fixes;
            CheckLink(pages.Cells[link.Address], "A", list, "F");
        }
    }

    private static ExcelRange Body(ExcelWorksheet sheet)
    {
        var end = sheet.Tables[0].Address.End;
        return sheet.Cells[5, 1, end.Row, end.Column];
    }

    private static void CheckLink(ExcelRange link, string source, ExcelWorksheet target, string destination)
    {
        var lookup = $"MATCH(INDEX(${source}:${source},ROW()),'{target.Name}'!${destination}:${destination},0)";
        Assert.StartsWith($"HYPERLINK(\"#'{target.Name}'!A\"&{lookup},\"", link.Formula);
        var id = link.Worksheet.Cells[source + link.Start.Row].Text;
        link.Formula = lookup;
        link.Calculate();
        var row = Convert.ToInt32(link.Value);
        Assert.Equal(id, target.Cells[destination + row].Text);
    }

    [Fact]
    public void Review_only_keeps_the_count_link_and_literal_input()
    {
        var run = Run();
        run.Pages.Add(new() { Url = "+cmd", Title = "=1+2" });
        run.Issues.Add(new() { Code = "duplicate-title", Url = "+cmd" });
        using var package = Export(run);
        var fixes = package.Workbook.Worksheets["Fix First"];
        Assert.Contains("No confirmed", fixes.Cells["A2"].Text);
        Assert.Equal("Needs Review (1)", fixes.Cells["C1"].Text);
        Assert.Equal("'Needs Review'!A1", Assert.IsType<ExcelHyperLink>(fixes.Cells["C1"].Hyperlink).ReferenceAddress);
        var pages = package.Workbook.Worksheets["Affected Pages"];
        Assert.Equal("+cmd", pages.Cells["C5"].Value);
        Assert.Equal("=1+2", pages.Cells["F5"].Value);
        Assert.Empty(pages.Cells["C5"].Formula);
        Assert.Empty(pages.Cells["F5"].Formula);
    }

    [Fact]
    public void Empty_workbook_explains_both_lists_and_links_to_contents()
    {
        using var package = Export(Run());
        var sheets = package.Workbook.Worksheets;
        Assert.Contains("No confirmed", sheets[0].Cells["A2"].Text);
        Assert.Contains("No decisions", sheets[1].Cells["A2"].Text);
        Assert.Contains("No evidence", sheets[2].Cells["A2"].Text);
        foreach (var sheet in sheets.Where(s => s.Name != "Crawl Summary"))
        {
            Assert.Contains(sheet.Cells, c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'Crawl Summary'!A1" });
            Assert.Contains(sheets["Crawl Summary"].Cells, c => c.Hyperlink is ExcelHyperLink link &&
                link.ReferenceAddress == $"'{sheet.Name}'!A1");
        }
    }

    [Fact]
    public void Legacy_link_without_edges_preserves_evidence_gaps()
    {
        var run = Run();
        run.CrawledAt = default;
        run.Pages.Add(new() { Url = Site, StatusCode = 404 });
        run.Issues.Add(new() { Code = "error-with-inbound-links", Url = Site, Detail = "saved detail" });
        run.Issues.Add(new() { Code = "missing-title", Url = Site });
        using var package = Export(run);
        var sheets = package.Workbook.Worksheets;
        Assert.Contains("No source links saved", sheets[0].Cells["B5"].Text);
        Assert.Equal("0", sheets[0].Cells["D5"].Text);
        Assert.Equal("0", sheets[0].Cells["G5"].Text);
        Assert.Contains("?", sheets[1].Cells["B5"].Text);
        Assert.Equal(Site, sheets[2].Cells["D5"].Value);
        Assert.Equal("saved detail", sheets[2].Cells["F5"].Value);
        Assert.Equal("Unknown", sheets[2].Cells["P5"].Text);
        Assert.Contains("No followed", sheets[2].Cells["Q5"].Text);
    }

    private static ExcelPackage Export(RunSnapshot run)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "report.xlsx");
            ExcelReport.Write(run, path);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
