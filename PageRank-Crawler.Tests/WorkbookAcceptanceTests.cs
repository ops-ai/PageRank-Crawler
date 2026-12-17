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
    public void Long_text_return_matches_the_original_page_even_with_literal_keys_and_sorting()
    {
        var run = Run();
        var original = Site + "/middle";
        run.Pages = [
            new() { Url = Site + "/z", Title = "Full text #1" },
            new() { Url = Site + "/y", Title = "FULL TEXT #2" },
            new() { Url = original, Title = new string('x', 33000) },
            new() { Url = Site + "/a", Title = "full TEXT #3" }
        ];
        using var book = Export(run);
        var sheets = book.Workbook.Worksheets;
        var pages = sheets["Page Stats"];
        var first = Rows(sheets, "Long Text").First(c => c[2] == pages.Name && c[3] == "Title");
        var link = first.Sheet.Cells[first.Number, 7];
        const string lookup = "MATCH(INDEX($A:$A,ROW()),'Page Stats'!$O:$O,0)";
        Assert.StartsWith($"HYPERLINK(\"#'Page Stats'!O\"&{lookup},", link.Formula);
        link.Formula = lookup;
        void CheckTarget()
        {
            link.Calculate();
            var target = link.GetValue<int>();
            Assert.Equal(original, pages.Cells[target, 1].Text);
            Assert.Equal(first[1], pages.Cells[target, 15].Text);
        }
        CheckTarget();
        var end = pages.Tables[0].Address.End;
        pages.Cells[2, 1, end.Row, end.Column].Sort(0);
        Assert.Equal(original, pages.Cells["A3"].Text);
        CheckTarget();
        Assert.Single(pages.Cells["O2:O5"], c => first[1].Equals(c.Text, StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public void Neighborhood_continuations_preserve_scope_key_and_first_destination()
    {
        var run = Run();
        run.GscImported = true;
        run.Keywords = ["car wash"];
        var areas = new List<NeighborhoodArea>();
        var padding = new string(' ', 33000);
        foreach (var name in new[] { "North", "East", "South" })
        {
            var url = Site + "/" + name;
            run.Pages.Add(new() { Url = url, Canonical = url, StatusCode = 200, Indexable = true,
                Study = [new() { Kind = "locationGeo", Values = new() {
                    ["latE7"] = (400000000 + areas.Count * 100000).ToString(), ["lngE7"] = "-830000000" } }] });
            areas.Add(new(name + "*?", "Columbus", "OH", "US", name, 40, -83, "City", new(2026, 1, 1))
                { Selected = true });
            for (int i = 0; i < 5; i++)
                run.Queries.Add(new() { Query = $"car wash {name} Columbus" + (name == "South" && i == 4 ? padding : ""),
                    Page = i < 3 ? "" : url, Impressions = 1, Ctr = .75 });
        }
        using var book = Export(run, 2, inputs: new() { Areas = areas });
        var sheets = book.Workbook.Worksheets;
        var plans = Rows(sheets, "Neighborhoods").ToArray();
        var stores = Rows(sheets, "Nearby Stores").ToArray();
        var queries = Rows(sheets, "Neighborhood Queries").ToArray();
        Assert.Equal(3, Rows(sheets, "Store Coverage").Count());
        Assert.NotNull(sheets["Store Coverage 2"]);
        Assert.Equal(3, plans.Length);
        Assert.Equal(9, stores.Length);
        Assert.Equal(15, queries.Length);
        foreach (var (name, count) in new[] { ("Neighborhoods", 2), ("Nearby Stores", 5), ("Neighborhood Queries", 8) })
        {
            for (int i = 1; i <= count; i++)
            {
                var page = sheets[i == 1 ? name : $"{name} {i}"];
                Assert.InRange(page.Tables[0].Address.End.Row, 5, 6);
                Assert.True(page.Tables[0].ShowFilter);
                Assert.Equal(100, page.View.ZoomScale);
                if (i > 1)
                {
                    var previous = i == 2 ? name : $"{name} {i - 1}";
                    Assert.Contains(page.Cells, c => c.Hyperlink is ExcelHyperLink link &&
                        link.ReferenceAddress == $"'{previous}'!A1");
                }
                if (i < count) Assert.Contains(page.Cells, c => c.Hyperlink is ExcelHyperLink link &&
                    link.ReferenceAddress == $"'{name} {i + 1}'!A1");
            }
        }
        foreach (var plan in plans)
        {
            var key = int.Parse(plan[plan.Sheet.Tables[0].Address.End.Column]);
            var destinations = stores.Where(r => r[13] == plan[20]).ToList();
            Assert.Equal("3", plan[8]);
            Assert.Equal(3, destinations.Count);
            Assert.True(plan.LinksTo(3, destinations.First()));
            Assert.All(destinations, d =>
            {
                Assert.True(d.LinksTo(2, plan));
                Assert.Equal(key, int.Parse(d[16]));
                Assert.True(d.Sheet.Column(10).Width >= 49);
            });
            for (var scope = 0; scope < 2; scope++)
            {
                var subset = queries.Where(q => q[10] == plan[20] && q[3] == (scope == 0 ? "Property only" : "Page attributed")).ToList();
                Assert.Equal(scope == 0 ? 3 : 2, subset.Count);
                Assert.True(plan.LinksTo(13 + scope, subset.First()));
                Assert.Contains($"*2+{scope}", plan.Sheet.Cells[plan.Number, 13 + scope].Formula);
                Assert.All(subset, q =>
                {
                    Assert.True(q.LinksTo(2, plan));
                    Assert.Contains("INT(INDEX(", q.Sheet.Cells[q.Number, 2].Formula);
                    Assert.Equal(2 * key + scope, int.Parse(q[12]));
                    Assert.Equal("0.00%", q.Sheet.Cells[q.Number, 8].Style.Numberformat.Format);
                    Assert.True(q.Sheet.Column(4).Width >= 42);
                });
            }
        }
        var longQuery = Assert.Single(queries, q => q[4].StartsWith("Full text #"));
        var parts = Rows(sheets, "Long Text").Where(c => c[1] == longQuery[4]).OrderBy(c => int.Parse(c[5])).ToArray();
        Assert.Equal(run.Queries[^1].Query, string.Concat(parts.Select(c => c[6])));
        Assert.All(parts, c =>
        {
            Assert.Equal(longQuery[10], c[4]);
            Assert.Contains($"#'{longQuery.Sheet.Name}'!D", c.Sheet.Cells[c.Number, 7].Formula);
        });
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

    private static ExcelPackage Export(RunSnapshot run, int rows = 10000, IReadOnlyList<HistoryRow>? history = null,
        NeighborhoodInputs? inputs = null)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.WriteCopies(run, [path], inputs, history, dataRowsPerSheet: rows);
            return new ExcelPackage(new MemoryStream(File.ReadAllBytes(path)));
        }
        finally { folder.Delete(true); }
    }
}
