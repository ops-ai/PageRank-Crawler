using PageRank_Crawler.Analysis;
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

    private static PageSnapshot SamplePage()
        => new()
        {
            Url = "https://example.com/shop",
            FinalUrl = "https://example.com/shop",
            StatusCode = 200,
            Title = "Shop",
            VisibleText = "Hello world",
            Links = [new SnapshotLink { From = "https://example.com/shop", To = "https://example.com/" }],
            Document = new DocumentCapture { Raw = new DocumentEvidence { Language = "raw-html" } },
            Study = [new() { Kind = "study-row" }],
            Http = new HttpObservation { Url = "https://example.com/shop" },
            VisibilityRenders = [new() { RequestUrl = "https://example.com/shop" }],
            RobotsDecision = new RobotsDecision("https://example.com/robots.txt", DateTimeOffset.UnixEpoch, "loaded", "Googlebot", "/", true),
            Navigation = new DeviceNavigation("https://example.com/shop", "https://example.com/shop", "https://example.com/shop")
        };
}
