using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class ExcelReportTests
{
    [Fact]
    public void Summary_is_the_first_sheet_and_explains_each_issue_type()
    {
        var snapshot = new RunSnapshot
        {
            Host = "example.com",
            StartUrl = "https://example.com/",
            CrawledAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
            GscImported = true,
            Gsc = new GscSummary
            {
                Source = "Search Console CSV export",
                StartDate = "2026-09-10",
                EndDate = "2026-12-09",
                Clicks = 130,
                Impressions = 1900,
                OtherHosts = [new GscHostTotal { Host = "www.example.com", Urls = 2, Clicks = 1200 }]
            },
            Pages =
            [
                new SnapshotPage { Url = "https://example.com/", StatusCode = 200, Indexable = true, InSitemap = true, Clicks = 100, Impressions = 900 },
                new SnapshotPage { Url = "https://example.com/store/", StatusCode = 200, Indexable = true },
                new SnapshotPage { Url = "https://example.com/store", StatusCode = 308, IndexableReason = "redirect" },
                new SnapshotPage { Url = "https://example.com/gone", StatusCode = 404, IndexableReason = "status-404" },
                new SnapshotPage { Url = "https://example.com/old-store", StatusCode = 404, IndexableReason = "not-crawled", GscOnly = true, Clicks = 12, Impressions = 80 }
            ],
            Issues =
            [
                new Issue { Code = "missing-h1", Url = "https://example.com/store/" },
                new Issue { Code = "missing-h1", Url = "https://example.com/" },
                new Issue { Code = "error-with-inbound-links", Url = "https://example.com/gone" }
            ]
        };

        var path = Path.Combine(Path.GetTempPath(), "pagerank-report-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            ExcelReport.Write(snapshot, path);
            using var package = new ExcelPackage(new FileInfo(path));
            var sheet = package.Workbook.Worksheets[0];
            Assert.Equal("Summary", sheet.Name);
            Assert.Equal("Issues", package.Workbook.Worksheets[1].Name);

            var cells = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var row = 1; row <= sheet.Dimension.End.Row; row++)
            {
                if (sheet.Cells[row, 1].Value is string label)
                    cells[label] = sheet.Cells[row, 2].Value;
            }

            Assert.Equal(4d, Convert.ToDouble(cells["URLs fetched"]));
            Assert.Equal(2d, Convert.ToDouble(cells["Indexable pages"]));
            Assert.Equal(1d, Convert.ToDouble(cells["Indexable pages missing from the sitemap"]));
            Assert.Equal(1d, Convert.ToDouble(cells["Errors (4xx and 5xx)"]));
            Assert.Equal(1d, Convert.ToDouble(cells["Of those, now returning an error"]));
            Assert.Equal(12d, Convert.ToDouble(cells["Clicks on the URLs returning an error"]));
            Assert.Equal("2026-09-10 to 2026-12-09", cells["Period"]);
            Assert.Equal(130d, Convert.ToDouble(cells["Clicks, whole property"]));
            Assert.Equal("2 URLs, 1,200 clicks", cells["Left out: www.example.com"]);
            Assert.Equal(2d, Convert.ToDouble(cells["missing-h1"]));

            var issueRow = Enumerable.Range(1, sheet.Dimension.End.Row).Single(row => sheet.Cells[row, 1].Value as string == "error-with-inbound-links");
            Assert.Equal(IssueGuide.Meaning("error-with-inbound-links"), sheet.Cells[issueRow, 3].Value);
            Assert.Equal(IssueGuide.Action("error-with-inbound-links"), sheet.Cells[issueRow, 4].Value);
            Assert.NotEqual("", IssueGuide.Meaning("striking-distance"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
