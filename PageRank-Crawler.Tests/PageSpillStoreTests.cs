using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class PageSpillStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pagerank-spill-" + Guid.NewGuid().ToString("N"));

    public PageSpillStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Compact_keeps_frontier_fields_and_drops_document_payloads()
    {
        var full = SamplePage();
        var compact = PageSpillStore.Compact(full);

        Assert.Equal(full.Url, compact.Url);
        Assert.Equal(full.VisibleText, compact.VisibleText);
        Assert.Equal(full.Links[0].To, compact.Links[0].To);
        Assert.Equal(full.Title, compact.Title);
        Assert.Null(compact.Document);
        Assert.Empty(compact.Study);
        Assert.Null(compact.Http);
        Assert.Empty(compact.VisibilityRenders);
        Assert.Null(compact.RobotsDecision);
        Assert.Null(compact.Navigation);
        Assert.NotNull(full.Document);
    }

    [Fact]
    public void Spill_writes_a_stable_sidecar_and_reload_restores_the_full_page()
    {
        var full = SamplePage();
        PageSpillStore.Write(_directory, full);

        var path = PageSpillStore.PathFor(_directory, full.Url);
        Assert.True(File.Exists(path));
        Assert.Equal(PageSpillStore.FileName(full.Url), Path.GetFileName(path));

        var loaded = PageSpillStore.TryLoadPage(_directory, full.Url);
        Assert.NotNull(loaded);
        Assert.Equal("Hello world", loaded.VisibleText);
        Assert.Equal("raw-html", loaded.Document?.Raw?.Language);
        Assert.Equal("study-row", Assert.Single(loaded.Study).Kind);

        var crawl = new CrawlResult
        {
            RunDirectory = _directory,
            Pages = [PageSpillStore.Compact(full)]
        };
        var reloaded = PageSpillStore.Resolve(crawl, crawl.Pages[0]);
        Assert.Equal("raw-html", reloaded.Document?.Raw?.Language);
        Assert.Null(crawl.Pages[0].Document);
    }

    [Fact]
    public void Analysis_without_a_run_directory_keeps_inline_document_evidence()
    {
        var full = SamplePage();
        full.StatusCode = 200;
        full.WordCount = 2;
        var crawl = new CrawlResult
        {
            StartUrl = full.Url,
            Host = "example.com",
            Pages = [full]
        };

        var snapshot = new CrawlAnalyzer(new()).Analyze(crawl, []);

        Assert.Equal("raw-html", Assert.Single(snapshot.Pages).Document?.Raw?.Language);
        Assert.Contains(snapshot.Pages[0].Study, row => row.Kind == "study-row");
    }

    [Fact]
    public void Analysis_of_a_spilled_crawl_does_not_require_documents_on_crawl_pages()
    {
        var full = SamplePage();
        full.StatusCode = 200;
        full.WordCount = 2;
        PageSpillStore.Write(_directory, full);
        var crawl = new CrawlResult
        {
            StartUrl = full.Url,
            Host = "example.com",
            RunDirectory = _directory,
            Pages = [PageSpillStore.Compact(full)]
        };

        var snapshot = new CrawlAnalyzer(new()).Analyze(crawl, []);

        Assert.Null(crawl.Pages[0].Document);
        Assert.Null(Assert.Single(snapshot.Pages).Document);
        Assert.Empty(snapshot.Pages[0].Study);
        Assert.NotNull(snapshot.Pages[0].Diagnostics);
        var sidecar = PageSpillStore.TryLoadEvidence(_directory, full.Url);
        Assert.Equal("raw-html", sidecar?.Document?.Raw?.Language);
        var request = Assert.Single(sidecar!.Document!.Raw!.Study, row => row.Kind == "request");
        Assert.Equal("true", request.Values.GetValueOrDefault("criticalCandidate"));
    }

    [Fact]
    public async Task Snapshot_load_hydrates_sidecars_and_still_reads_legacy_inline_documents()
    {
        var run = Path.Combine(_directory, "run");
        Directory.CreateDirectory(run);
        var snapshot = new RunSnapshot
        {
            Host = "example.com",
            StartUrl = "https://example.com/",
            CrawledAt = DateTimeOffset.UnixEpoch,
            Pages =
            [
                new SnapshotPage
                {
                    Url = "https://example.com/",
                    Title = "Home",
                    Document = new DocumentCapture { Raw = new DocumentEvidence { Language = "en" } },
                    Study = [new() { Kind = "fingerprint" }]
                }
            ]
        };

        await RunSnapshotStore.SaveAsync(snapshot, run, default, updateLatest: false);
        var snapshotPath = Path.Combine(run, "snapshot.json");
        var json = await File.ReadAllTextAsync(snapshotPath);
        Assert.DoesNotContain("\"language\": \"en\"", json);
        Assert.NotNull(snapshot.Pages[0].Document);

        var hydrated = RunSnapshotStore.Load(snapshotPath);
        Assert.Equal("en", hydrated.Pages[0].Document?.Raw?.Language);
        Assert.Equal("fingerprint", Assert.Single(hydrated.Pages[0].Study).Kind);

        var skipped = RunSnapshotStore.Load(snapshotPath, hydrateEvidence: false);
        Assert.Null(skipped.Pages[0].Document);
        Assert.Empty(skipped.Pages[0].Study);

        var host = Path.Combine(_directory, "host");
        var stamped = Path.Combine(host, "20260101-000000");
        Directory.CreateDirectory(stamped);
        await RunSnapshotStore.SaveAsync(snapshot, stamped, default);
        var latest = RunSnapshotStore.Load(Path.Combine(host, "latest.json"));
        Assert.Equal("en", latest.Pages[0].Document?.Raw?.Language);

        var newer = Path.Combine(host, "20260102-000000");
        Directory.CreateDirectory(newer);
        var newerSnapshot = new RunSnapshot
        {
            Host = "example.com",
            StartUrl = "https://example.com/",
            CrawledAt = snapshot.CrawledAt.AddDays(1),
            Pages =
            [
                new SnapshotPage
                {
                    Url = "https://example.com/",
                    Title = "Newer",
                    Document = new DocumentCapture { Raw = new DocumentEvidence { Language = "de" } }
                }
            ]
        };
        await RunSnapshotStore.SaveAsync(newerSnapshot, newer, default, updateLatest: false);
        var retained = RunSnapshotStore.Load(Path.Combine(host, "latest.json"));
        Assert.Equal("en", retained.Pages[0].Document?.Raw?.Language);
        Assert.Equal(stamped, retained.EvidenceDirectory);

        var legacy = Path.Combine(_directory, "legacy");
        Directory.CreateDirectory(legacy);
        await File.WriteAllTextAsync(
            Path.Combine(legacy, "snapshot.json"),
            """
            {
              "host": "example.com",
              "startUrl": "https://example.com/",
              "pages": [
                {
                  "url": "https://example.com/",
                  "document": { "raw": { "language": "fr" } },
                  "study": [ { "kind": "legacy" } ]
                }
              ]
            }
            """);

        var legacyLoaded = RunSnapshotStore.Load(Path.Combine(legacy, "snapshot.json"));
        Assert.Equal("fr", legacyLoaded.Pages[0].Document?.Raw?.Language);
        Assert.Equal("legacy", Assert.Single(legacyLoaded.Pages[0].Study).Kind);
        Assert.False(Directory.Exists(Path.Combine(legacy, "pages")));
    }

    [Fact]
    public async Task Publication_and_replay_build_a_workbook_from_compact_sidecars()
    {
        var host = "example.com";
        var stamp = "20260101-000000";
        var run = Path.Combine(_directory, host, stamp);
        Directory.CreateDirectory(run);
        var page = SamplePage();
        page.StatusCode = 200;
        page.WordCount = 2;
        PageSpillStore.Write(run, page);
        var snapshot = new RunSnapshot
        {
            Host = host,
            StartUrl = page.Url,
            EvidenceVersion = "v1",
            PhaseTwoVersion = "v1",
            EvidenceDirectory = run,
            Pages =
            [
                new SnapshotPage
                {
                    Url = page.Url,
                    FinalUrl = page.FinalUrl,
                    StatusCode = 200,
                    Indexable = true,
                    Title = page.Title,
                    Diagnostics = new() { Representation = "raw" }
                }
            ]
        };

        await ReportPublisher.SaveAndPublishAsync(
            snapshot,
            _directory,
            run,
            new(LocationMode.Off),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            default);

        Assert.Null(Assert.Single(snapshot.Pages).Document);
        Assert.Empty(snapshot.Pages[0].Study);
        var published = Path.Combine(run, host + ".xlsx");
        Assert.True(File.Exists(published));
        using (var book = new OfficeOpenXml.ExcelPackage(new FileInfo(published)))
        {
            var summary = book.Workbook.Worksheets["Crawl Summary"];
            var captured = summary.Cells.First(cell => cell.Text == "Pages with captured documents");
            Assert.Equal("1", summary.Cells[captured.Start.Row, captured.Start.Column + 1].Text);
        }

        var replay = Path.Combine(_directory, "replay.xlsx");
        ReportPublisher.Replay(Path.Combine(run, "snapshot.json"), replay, new(LocationMode.Off), _directory, default);
        Assert.True(File.Exists(replay));
        var compact = RunSnapshotStore.Load(Path.Combine(run, "snapshot.json"), hydrateEvidence: false);
        Assert.Null(Assert.Single(compact.Pages).Document);
        Assert.Empty(compact.Pages[0].Study);
        File.Delete(Path.GetFullPath(host + ".xlsx"));
    }

    [Fact]
    public void Query_coverage_ignores_successful_pages_without_a_captured_representation()
    {
        var snapshot = new RunSnapshot
        {
            EvidenceVersion = "v1",
            Pages =
            [
                new SnapshotPage
                {
                    Url = "https://example.com/file.pdf",
                    StatusCode = 200,
                    Title = "Brochure",
                    MetaDescription = "Download the brochure",
                    Diagnostics = new() { Representation = null }
                },
                new SnapshotPage
                {
                    Url = "https://example.com/",
                    StatusCode = 200,
                    Title = "Premier puppies",
                    MetaDescription = "Healthy puppies",
                    Diagnostics = new() { Representation = "raw" }
                }
            ],
            Queries =
            [
                new() { Page = "https://example.com/file.pdf", Query = "brochure", Impressions = 40 },
                new() { Page = "https://example.com/", Query = "puppies", Impressions = 10 }
            ]
        };

        SearchCoverage.Update(snapshot);

        Assert.DoesNotContain(snapshot.QueryCoverage, row => row.Page.EndsWith(".pdf", StringComparison.Ordinal));
        Assert.Contains(snapshot.QueryCoverage, row => row.Page == "https://example.com/");
    }

    private static PageSnapshot SamplePage()
        => new()
        {
            Url = "https://example.com/shop",
            FinalUrl = "https://example.com/shop",
            StatusCode = 200,
            Title = "Shop",
            VisibleText = "Hello world",
            Links = [new SnapshotLink { From = "https://example.com/shop", To = "https://example.com/" }],
            Document = new DocumentCapture
            {
                Raw = new DocumentEvidence
                {
                    Language = "raw-html",
                    Study = [new() { Kind = "request", Subject = "https://example.com/app.css", Source = "chrome", Values = { ["kind"] = "Stylesheet" } }]
                }
            },
            Study = [new() { Kind = "study-row" }],
            Http = new HttpObservation { Url = "https://example.com/shop" },
            VisibilityRenders = [new() { RequestUrl = "https://example.com/shop" }],
            RobotsDecision = new RobotsDecision("https://example.com/robots.txt", DateTimeOffset.UnixEpoch, "loaded", "Googlebot", "/", true),
            Navigation = new DeviceNavigation("https://example.com/shop", "https://example.com/shop", "https://example.com/shop")
        };
}
