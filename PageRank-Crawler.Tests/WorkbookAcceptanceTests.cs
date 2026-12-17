using OfficeOpenXml;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class WorkbookAcceptanceTests
{
    [Fact]
    public void Workbook_round_trip_preserves_every_finding()
    {
        var run = Login();
        run.CrawledAt = default;
        foreach (var path in new[] { "/dead", "/no-edges", "/another", "/fourth" })
        {
            run.Pages.Add(new() { Url = Site + path, StatusCode = 404 });
            run.Issues.Add(new() { Url = Site + path, Code = "error-with-inbound-links" });
        }
        run.Links = [
            new() { From = Site, To = Site + "/dead", Count = 4, AnchorText = "=1+2" },
            new() { From = Site, To = Site + "/dead", Count = 2, AnchorText = "车 🚘" },
            new() { From = Site + "/" + new string('x', 210), To = Site + "/dead" }
        ];
        using var book = Export(run, 3);
        var sheets = book.Workbook.Worksheets;
        Assert.Equal(new[] { "Fix First", "Needs Review", "Affected Pages", "Crawl Summary" },
            sheets.Take(4).Select(s => s.Name));
        var decisions = Rows(sheets, "Fix First").Concat(Rows(sheets, "Needs Review")).ToDictionary(r => r[6]);
        var evidence = Rows(sheets, "Affected Pages").ToArray();
        var issues = Rows(sheets, "Issue Detail").ToArray();
        var history = Rows(sheets, "Finding History").ToArray();
        Assert.Equal(run.Issues.Count, issues.Length);
        var unmappedIssues = issues.Where(r => !decisions.ContainsKey(r[5]));
        Assert.Empty(unmappedIssues);
        Assert.Equal(5, decisions.Count);
        Assert.Equal(decisions.Keys.Order(), history.Select(r => r[1]).Order());
        var expectedEvidenceRows = 12 + 3 + 3;
        var exportedRows = evidence.Length;
        Assert.Equal(expectedEvidenceRows, exportedRows);
        var danglingLinks = evidence.Where(e => !decisions.TryGetValue(e[1], out var d) || !e.LinksTo(2, d))
            .Concat(decisions.Values.Where(d => !evidence.Any(e => e[1] == d[6] && d.LinksTo(5, e))))
            .Concat(history.Where(h => !evidence.Any(e => e[1] == h[1] && h.LinksTo(3, e))));
        Assert.Empty(danglingLinks);
        foreach (var group in evidence.GroupBy(e => e[1]))
        {
            var expectedDistinctSources = group.Select(e => e[3]).Where(s => s != "").Distinct().Count();
            var displayedCount = int.Parse(decisions[group.Key][4]);
            Assert.Equal(expectedDistinctSources, displayedCount);
            Assert.Equal(group.Sum(e => int.Parse(e[7])), int.Parse(decisions[group.Key][7]));
        }
        Assert.Contains(evidence, e => e[5] == "=1+2" && e.Sheet.Cells[e.Number, 5].Formula == "");
        Assert.Contains(evidence, e => e[5] == "车 🚘");
        Assert.Contains(evidence, e => e[4] == Site + "/no-edges" && e[16] == "Unknown" && e[17].Contains("No followed"));
        Assert.Equal(6, evidence.Select(e => e.Sheet).Distinct().Count());
        foreach (var sheet in sheets.Where(s => s.Tables.Count > 0))
        {
            Assert.True(sheet.Tables[0].ShowFilter);
            if (sheet.Name.StartsWith("Affected Pages") || sheet.Name.StartsWith("Fix First"))
            {
                var rows = Rows(sheets, sheet.Name).Where(r => r.Sheet == sheet);
                Assert.Single(rows.Select(r => sheet.Row(r.Number).Height).Distinct());
            }
        }
    }

    [Fact]
    public void Oversized_raw_and_history_evidence_reassembles_after_sorting()
    {
        var run = Run();
        run.StartUrl = Site + "/" + new string('y', 40000);
        var value = "=" + new string('x', 1022) + "🚘" + new string('x', 31741) + "🚘" + new string('ø', 40000) + "終";
        var lines = string.Join("\n", Enumerable.Repeat("line", 256));
        run.Pages.Add(new() { Url = Site, Title = value, H1 = value[..32766] + "!", MetaDescription = lines });
        run.Issues.Add(new() { Url = Site, Code = "duplicate-title", Detail = value });
        var prior = Assert.Single(FindingBuilder.Build(run));
        var history = Assert.Single(FindingHistory.Compare(run, [])) with { PriorEvidence = prior.Evidence };
        using var book = Export(run, 2, [history]);
        var sheets = book.Workbook.Worksheets;
        Assert.All(sheets, s => Assert.DoesNotContain(s.Cells, c => c.Value is string t && t.Length > 32767));
        Assert.Contains(sheets["Page Stats"].Cells, c => c.Value as string == run.Pages[0].H1);
        var chunks = Rows(sheets, "Long Text").Reverse().ToArray();
        Assert.Equal(run.StartUrl, string.Concat(chunks.Where(c => c[2] == "Crawl Summary")
            .OrderBy(c => int.Parse(c[5])).Select(c => c[6])));
        Assert.NotNull(sheets["Long Text 2"]);
        Assert.Equal(lines, string.Concat(chunks.Where(c => c[2] == "Page Stats" && c[3] == "MetaDescription")
            .OrderBy(c => int.Parse(c[5])).Select(c => c[6])));
        foreach (var source in new[] { "Issue Detail", "Affected Pages", "Finding History", "Page Stats" })
        {
            var parts = chunks.Where(c => c[2] == source && c[3] != "MetaDescription").GroupBy(c => c[1]).First();
            Assert.All(parts, c =>
            {
                if (source != "Page Stats") Assert.Equal(prior.Id, c[4]);
                Assert.Empty(c.Sheet.Cells[c.Number, 6].Formula);
                Assert.Contains($"#'{source}'!", c.Sheet.Cells[c.Number, 7].Formula);
                Assert.Contains(sheets[source].Cells, sourceCell => sourceCell.Text == c[1]);
            });
            Assert.Contains(value, string.Concat(parts.OrderBy(c => int.Parse(c[5])).Select(c => c[6])));
        }
    }

    [Fact]
    public void Zero_issues_with_optional_sources_and_a_repeated_metric()
    {
        var run = Run();
        run.OptionalImports = new() { MerchantFile = "空.csv" };
        run.PhaseTwoVersion = PhaseTwoCatalog.Version;
        run.PhaseTwoOptions = new(false, false, false, false, false);
        var metric = PhaseTwoCatalog.Rows.GroupBy(r => r.Metric).First(g => g.Count() > 1).Key.Split('.', 2);
        for (var i = 0; i < 14; i++)
        {
            var observation = EvidenceRecord.At(metric[0], $"subject-{i}", "fixture");
            observation.Put(metric[1], i);
            run.Study.Add(observation);
        }
        using var book = Export(run);
        var sheets = book.Workbook.Worksheets;
        Assert.Empty(Rows(sheets, "Affected Pages"));
        Assert.Contains(sheets["Merchant Offers"].Cells, c => c.Text.Contains("No matching"));
        Assert.Contains(sheets["Data Sources"].Cells, c => c.Text == "空.csv");
        var samples = Rows(sheets, "Measurement Samples").ToList();
        Assert.Equal(12, samples.Count);
        Assert.All(samples, r => Assert.Equal("14", r[7]));
        var fields = Rows(sheets, "Field Reference").ToLookup(r => r[2], r => r[5]);
        Assert.Contains("Unix milliseconds", fields["alternate.lastModifiedMs"]);
        Assert.Contains("Unix seconds", fields["siteHistory.observedAtSec"]);
        Assert.Contains("seconds", fields["stream.durationSec"]);
        Assert.Contains("days", fields["pageHistory.hostAgeDays"]);
    }

    private record Row(ExcelWorksheet Sheet, int Number)
    {
        public string this[int column] => Sheet.Cells[Number, column].Text;
        public bool LinksTo(int column, Row other) =>
            Sheet.Cells[Number, column].Formula.Contains($"#'{other.Sheet.Name}'!A");
    }

    private static IEnumerable<Row> Rows(ExcelWorksheets sheets, string name)
    {
        foreach (var sheet in sheets.Where(s => s.Name == name || s.Name.StartsWith(name + " ")))
        {
            if (sheet.Tables.Count == 0) continue;
            var address = sheet.Tables[0].Address;
            for (int i = address.Start.Row + 1; i <= address.End.Row; i++) yield return new(sheet, i);
        }
    }

    private static ExcelPackage Export(RunSnapshot run, int rows = 10000, IReadOnlyList<HistoryRow>? history = null)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.WriteCopies(run, [path], history: history, dataRowsPerSheet: rows);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally { folder.Delete(true); }
    }
}
