using System.Net;
using System.Text;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class PhaseTwoAttributionTests
{
    private static readonly Uri Home = new("https://fixture.example/");

    private static RunSnapshot Run(DocumentEvidence doc)
    {
        var p = new SnapshotPage
        {
            Url = Home.AbsoluteUri,
            Document = new() { Rendered = doc },
            StatusCode = 200,
        };
        var fp = EvidenceRecord.At("fingerprint", p.Url, "test");
        fp.Put("comparison", "mobile");
        fp.Put("rendered", "01");
        fp.Put("complete", true);
        p.Study.Add(fp);
        return new()
        {
            Host = Home.Host,
            StartUrl = Home.AbsoluteUri,
            Pages = [p],
            PhaseTwoVersion = PhaseTwoCatalog.Version,
            CrawledAt = new(2025, 1, 1, 12, 0, 0, TimeSpan.FromHours(-6)),
        };
    }

    private static EvidenceRecord Record(
        string kind,
        string subject,
        params (string, string)[] values
    )
    {
        var r = EvidenceRecord.At(kind, subject, "fixture");
        foreach (var (k, v) in values)
            r.Put(k, v);
        return r;
    }

    [Theory]
    [InlineData("audio", false)]
    [InlineData("video", true)]
    public void Video_fields_require_a_video_element_and_use_epoch_units(
        string element,
        bool eligible
    )
    {
        var doc = new DocumentEvidence
        {
            Study =
            [
                Record(
                    "media",
                    new Uri(Home, "media").AbsoluteUri,
                    ("kind", element),
                    ("durationSec", "2.5"),
                    ("lang", "en")
                ),
            ],
        };
        var run = Run(doc);
        PhaseTwoAnalysis.Apply(run, new(Home));
        PhaseTwoHistory.Apply(run, []);
        var page = run.Pages[0];
        Assert.Equal(
            eligible,
            page.Study.Any(r =>
                r.Kind == "video"
                && r.Values.GetValueOrDefault("durationMs") == "2500"
                && r.Values.GetValueOrDefault("lang") == "en"
            )
        );
        Assert.Equal(
            eligible,
            page.Study.Any(r =>
                r.Kind == "mediaHistory"
                && r.Values.GetValueOrDefault("firstSeenSec") == "1735754400"
            )
        );
        var site = Assert.Single(run.Study, r => r.Kind == "siteHistory" && r.Subject == Home.Host);
        Assert.Equal("1735754400", site.Values["observedAtSec"]);
        Assert.Equal("1735754400", site.Values["latestFirstSeenSec"]);
        Assert.All(
            PhaseTwoReport.Fields(run).Where(f => f.Metric.StartsWith("video.")),
            f => Assert.Equal(eligible, f.Observations > 0)
        );
    }

    [Fact]
    public void Location_coordinates_require_a_location_subject_and_product_dimensions_require_inspected_bytes()
    {
        var doc = new DocumentEvidence();
        PublisherMarkup.ReadScripts(
            [
                """
                {"@graph":[{"@type":"Person","geo":{"latitude":1,"longitude":2}},{"@type":"AutoWash","geo":{"latitude":3,"longitude":4}},
                {"@type":"Product","image":{"@type":"ImageObject","contentUrl":"/a.png","width":999,"height":888}},
                {"@type":"Product","image":{"@type":"ImageObject","contentUrl":"/missing.png","width":500,"height":500}},
                {"@type":"NewsArticle","datePublished":"2025-01-01T18:00:00Z"}]}
                """,
            ],
            Home,
            "raw JSON-LD",
            doc.Study
        );
        doc.Study.Add(
            Record(
                "asset",
                new Uri(Home, "a.png").AbsoluteUri,
                ("state", "complete"),
                ("width", "32"),
                ("height", "44")
            )
        );
        var run = Run(doc);
        PhaseTwoAnalysis.Apply(run, new(Home));
        PhaseTwoHistory.Apply(run, []);
        var rows = run.Pages[0].Study;
        Assert.Equal(2, rows.Count(r => r.Kind == "geo" && r.Values.ContainsKey("latitude")));
        Assert.Equal("30000000", Assert.Single(rows, r => r.Kind == "locationGeo").Values["latE7"]);
        var dimensions = Assert.Single(rows, r => r.Kind == "productImage");
        Assert.Equal("32", dimensions.Values["width"]);
        Assert.Equal("44", dimensions.Values["height"]);
        Assert.EndsWith("/a.png", dimensions.Subject);
        Assert.Contains(
            run.Study,
            r => r.Values.GetValueOrDefault("latestBylineSec") == "1735754400"
        );
    }

    [Fact]
    public async Task Preview_requires_an_original_and_only_caption_tracks_attached_to_the_video_produce_cues()
    {
        var doc = new DocumentEvidence();
        PublisherMarkup.ReadScripts(
            [
                """
                {"@graph":[{"@type":"Organization","trailer":{"@type":"VideoObject","contentUrl":"/unrelated"}},
                {"@type":"VideoObject","contentUrl":"/video","trailer":{"@type":"VideoObject","contentUrl":"/preview"}}]}
                """,
            ],
            Home,
            "raw JSON-LD",
            doc.Study
        );
        var video = new Uri(Home, "video").AbsoluteUri;
        doc.Study.Add(Record("media", video, ("kind", "video")));
        foreach (var kind in new[] { "captions", "chapters", "metadata", "subtitles" })
            doc.Study.Add(
                Record(
                    "track",
                    new Uri(Home, kind).AbsoluteUri,
                    ("kind", kind),
                    ("mediaKind", "video"),
                    ("media", kind == "subtitles" ? "https://other.example/other" : video),
                    ("language", "en")
                )
            );
        using var http = new HttpClient(
            new Handler(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(
                    req.RequestUri!.LocalPath == "/captions"
                        ? Encoding.UTF8.GetBytes("WEBVTT\n\n00:01.000 --> 00:02.000\nCorrect cue")
                        : [0, 0, 0, 16, 102, 116, 121, 112, 109, 112, 52, 50, 0, 0, 0, 0]
                )
                {
                    Headers =
                    {
                        ContentType = new(
                            req.RequestUri!.LocalPath == "/captions" ? "text/vtt" : "video/mp4"
                        ),
                    },
                },
            })
        );
        await AssetCollector.CollectAsync(
            http,
            new Allowed(),
            Home,
            new() { Rendered = doc },
            "fixture",
            default
        );
        var preview = Assert.Single(doc.Study, r => r.Kind == "preview");
        Assert.Equal(video, preview.Values["original"]);
        Assert.EndsWith("/preview", preview.Subject);
        var cue = Assert.Single(doc.Study, r => r.Kind == "cue");
        Assert.Equal("Correct cue", cue.Values["text"]);
        Assert.Equal(video, cue.Subject);
        Assert.DoesNotContain(
            doc.Study,
            r => r.Kind == "relatedAsset" && r.Subject.EndsWith("/unrelated")
        );
    }

    [Fact]
    public async Task Asset_read_deadline_applies_after_response_headers()
    {
        var doc = new DocumentEvidence
        {
            ImageOccurrences =
            [
                new(new Uri(Home, "slow.png").AbsoluteUri, "", null, null, null, null, null),
            ],
        };
        using var http = new HttpClient(
            new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new StalledStream()),
            })
        )
        {
            Timeout = TimeSpan.FromMilliseconds(150),
        };
        await AssetCollector
            .CollectAsync(http, new Allowed(), Home, new() { Raw = doc }, "fixture", default)
            .WaitAsync(TimeSpan.FromSeconds(5));
        var asset = Assert.Single(doc.Study, r => r.Kind == "asset");
        Assert.Equal("timeout", asset.Values["state"]);
        Assert.False(asset.Values.ContainsKey("completeBytes"));
        Assert.False(asset.Values.ContainsKey("sha256"));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken token
        ) => Task.FromResult(reply(req));
    }

    private sealed class Allowed : IRobotsPolicy
    {
        public bool IsAllowed(Uri u) => true;

        public IReadOnlyList<string> Sitemaps => [];
    }

    private sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken token = default
        )
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }
    }
}
