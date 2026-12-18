using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class PhaseTwoTests
{
    private static readonly Uri Site = new("https://wash.example/");

    private static SnapshotPage Page(string path = "") =>
        new()
        {
            Url = new Uri(Site, path).AbsoluteUri,
            StatusCode = 200,
            Document = new() { Raw = new() },
        };

    private static List<EvidenceRecord> Markup(string json)
    {
        var p = Page();
        var doc = PageExtractor
            .FromHtml("<script type='application/ld+json'>" + json + "</script>", Site)
            .Evidence!;
        PublisherAnalysis.Analyze(p, doc, doc.Study, null);
        return p.Study;
    }

    private static bool Has(
        IEnumerable<EvidenceRecord> rows,
        string kind,
        string key,
        string value
    ) => rows.Any(r => r.Kind == kind && r.Values.GetValueOrDefault(key) == value);

    [Fact]
    public void Catalog_matches_the_exact_revision_two_phase_two_key_set()
    {
        var fields = PhaseTwoCatalog.Rows;
        Assert.Equal(591, fields.Count);
        var digest = SHA256.HashData(
            Encoding.UTF8.GetBytes(
                string.Join('\n', fields.Select(r => r.SourceKey).Order(StringComparer.Ordinal))
            )
        );
        Assert.Equal(
            "363d5f317fb105f1679835b7945938c6dd8b72058a1d2bbf83cd943f50676b89",
            Convert.ToHexStringLower(digest)
        );
        Assert.All(
            fields,
            r =>
            {
                Assert.Contains('.', r.Metric);
                Assert.NotEmpty(r.Plan);
                Assert.NotEmpty(r.PreviousEvidence);
            }
        );
        var experiment = Page();
        var marker = EvidenceRecord.At("style", "node-0", "rendered DOM");
        marker.Put("opacity", 0);
        experiment.Document!.Raw!.Study.Add(marker);
        var run = new RunSnapshot { Pages = [experiment] };
        Assert.Contains(
            PhaseTwoReport.Fields(run),
            r => r.Metric == "style.opacity" && r.Observations == 1
        );
        Assert.Contains(
            PhaseTwoReport.Fields(run),
            r => r.Metric == "preview.bytes" && r.Observations == 0
        );
        Assert.Equal("0", Assert.Single(PhaseTwoReport.Samples(run)).Value);
    }

    [Fact]
    public void Publisher_subjects_preserve_coordinates_hours_money_and_typed_identifiers()
    {
        var rows = Markup(
            """
            {"@graph":[{"@type":"AutoWash","name":"East Bay","telephone":"+1 650 253 0000",
            "address":{"@type":"PostalAddress","streetAddress":"1 Main St","addressCountry":"US"},
            "geo":{"latitude":37.4155555,"longitude":-122.1},
            "openingHoursSpecification":{"dayOfWeek":"https://schema.org/Sunday","opens":"23:30","closes":"01:15"}},
            {"@type":"Product","name":"Pass","gtin13":"4006381333931","offers":{"price":"-12.34","priceCurrency":"USD"}},
            {"@type":"ItemList","name":"Wash menu"},{"@type":"Book","isbn":"0-306-40615-2"},
            {"@type":"BreadcrumbList","itemListElement":[{"position":1,"item":{"@id":"/shop","name":"Shop"}}]}]}
            """
        );
        Assert.True(Has(rows, "geo", "latE6", "37415556"));
        Assert.True(Has(rows, "geo", "lngE7", "-1221000000"));
        Assert.True(Has(rows, "address", "street", "1 Main St"));
        Assert.True(Has(rows, "phone", "nationalNumber", "6502530000"));
        Assert.True(Has(rows, "hours", "endWeekSecond", "4500"));
        Assert.True(Has(rows, "money", "units", "-12"));
        Assert.True(Has(rows, "money", "nanos", "-340000000"));
        Assert.True(Has(rows, "offer", "gtinValue", "4006381333931"));
        Assert.True(Has(rows, "offer", "listTitle", "Wash menu"));
        Assert.True(Has(rows, "book", "isbn", "0-306-40615-2"));
        Assert.True(Has(rows, "crumb", "url", "https://wash.example/shop"));
        Assert.True(Has(rows, "property", "integer", "1"));
        Assert.False(Has(rows, "property", "integer", "4006381333931"));
        Assert.False(Has(rows, "address", "recipients", "East Bay"));
    }

    [Fact]
    public void Publisher_measurements_require_explicit_values_and_subject()
    {
        var rows = Markup(
            """
            {"@graph":[{"@type":"SoftwareApplication","name":"Wash App","publisher":{"@type":"Organization","name":"App Vendor","url":"https://app.example/"},
            "offers":{"price":"1.95","priceCurrency":"EUR","eligibleRegion":"DE"},"aggregateRating":{"ratingValue":4,"reviewCount":10}},
            {"@type":"Offer","price":"-79228162514264337593543950335","priceCurrency":"USD"},
            {"@type":"ImageObject","license":"https://creativecommons.org/licenses/by/4.0/","creditText":"Author"},
            {"@type":"Event","startDate":"2024-02-29T12:30:27.123+01:30","endDate":"2024-02-30"},
            {"@type":"NewsArticle","datePublished":"2024-02"},{"@type":"QAPage"},
            {"@type":"GeoCoordinates","latitude":"-79228162514264337593543950335","longitude":190}]}
            """
        );
        Assert.True(Has(rows, "software", "vendor", "App Vendor"));
        Assert.True(Has(rows, "softwareOffer", "countryCode", "DE"));
        Assert.True(Has(rows, "software", "reviewCount", "10"));
        Assert.True(Has(rows, "rights", "licenseType", "CC by"));
        Assert.True(Has(rows, "date", "timeZoneOffsetSeconds", "5400"));
        Assert.True(Has(rows, "date", "nanos", "123000000"));
        Assert.True(Has(rows, "date", "precisionMark", "month"));
        Assert.DoesNotContain(rows, r => r.Kind == "date" && r.Values.ContainsKey("bylineInstant"));
        Assert.DoesNotContain(
            rows,
            r => r.Kind == "date" && r.Values.GetValueOrDefault("literal") == "2024-02-30"
        );
        Assert.True(Has(rows, "pageType", "isQnaPage", "true"));
        Assert.DoesNotContain(rows, r => r.Kind == "geo" && r.Values.Count != 0);
    }

    [Fact]
    public void Owner_inventory_and_alternate_headers_join_only_to_matching_page()
    {
        var source = Page();
        var target = Page("fr");
        target.Document!.Raw!.Language = "fr";
        source.Http = new()
        {
            ResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Link"] = ["</fr>; rel=\"alternate\"; hreflang=\"fr-CA\""],
                ["Last-Modified"] = ["Sat, 01 Jan 2000 00:00:00 GMT"],
            },
        };
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                file,
                """[{"url":"https://wash.example/","brandId":"brand","locationId":"one","active":true,"timezone":"America/New_York"},{"url":"https://wash.example/store","brandId":"brand","locationId":"two","active":true}]"""
            );
            PhaseTwoAnalysis.Apply(new() { Pages = [source, target] }, new(Site), file);
            Assert.True(Has(source.Study, "owner", "timezone", "America/New_York"));
            Assert.True(Has(source.Study, "location", "verifiedLocationCount", "2"));
            Assert.True(Has(source.Study, "alternate", "parsedRegion", "CA"));
            Assert.True(Has(source.Study, "alternate", "targetStatus", "200"));
            Assert.True(Has(source.Study, "alternate", "targetLanguage", "fr"));
            Assert.DoesNotContain(source.Study, r => r.Kind == "alternate" && r.Values.ContainsKey("lastModifiedMs"));
            Assert.DoesNotContain(target.Study, r => r.Kind == "owner");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Browser_events_keep_redirect_hops_body_bytes_and_optional_message_text_distinct()
    {
        var events = new BrowserEvents(true);
        void Emit(string name, string json)
        {
            using var message = JsonDocument.Parse(json);
            events.Observe(name, message.RootElement);
        }
        Emit(
            "Network.requestWillBeSent",
            """{"requestId":"1","request":{"url":"https://site.example/old","method":"GET"}}"""
        );
        Emit(
            "Network.requestWillBeSent",
            """{"requestId":"1","redirectResponse":{"status":301},"request":{"url":"https://site.example/new","method":"GET"}}"""
        );
        Emit("Network.dataReceived", """{"requestId":"1","dataLength":7}""");
        Emit("Network.loadingFinished", """{"requestId":"1","encodedDataLength":11}""");
        Emit(
            "Runtime.consoleAPICalled",
            """{"timestamp":1,"type":"log","args":[{"value":"token=abc123"}],"stackTrace":{"callFrames":[{"url":"https://site.example/app.js","lineNumber":9}]}}"""
        );
        Emit("Page.windowOpen", """{"url":"https://site.example/window","windowName":"Sample"}""");
        var rows = events.Snapshot();
        Assert.True(Has(rows, "request", "status", "301"));
        Assert.True(Has(rows, "request", "bodyBytes", "7"));
        Assert.True(Has(rows, "console", "message", "[redacted]"));
        Assert.True(Has(rows, "stack", "line", "9"));
        Assert.DoesNotContain(rows, r => r.Kind == "popup" && r.Values.ContainsKey("allowed"));
        events.Opened("https://site.example/window");
        Assert.True(Has(events.Snapshot(), "popup", "allowed", "true"));
    }

    [Fact]
    public void History_compares_matching_successful_observations_and_keeps_absence_unknown_on_a_capped_capture()
    {
        RunSnapshot Run(
            int day,
            string profile,
            string hash,
            bool capped,
            bool anchor,
            int status = 200
        )
        {
            var p = Page();
            p.StatusCode = status;
            p.Document!.Raw!.SampleLimitReached = capped;
            if (anchor)
                p.Document.Raw.Anchors.Add(
                    new() { Href = "https://wash.example/store", Text = "Store" }
                );
            var fp = EvidenceRecord.At("fingerprint", p.Url, "raw");
            fp.Put("comparison", profile);
            fp.Put("raw", hash);
            fp.Put("complete", true);
            p.Study.Add(fp);
            return new()
            {
                Pages = [p],
                StartUrl = p.Url,
                Host = Site.Host,
                PhaseTwoVersion = PhaseTwoCatalog.Version,
                CrawledAt = new(2025, 1, day, 0, 0, 0, TimeSpan.Zero),
            };
        }
        var first = Run(1, "mobile", "00", false, true);
        var other = Run(2, "desktop", "ff", false, false);
        var failure = Run(3, "mobile", "ff", false, false, 503);
        var next = Run(4, "mobile", "0f", true, false);
        PhaseTwoHistory.Apply(first, []);
        PhaseTwoHistory.Apply(next, [first, other, failure]);
        var rows = next.Pages[0].Study;
        Assert.True(Has(rows, "pageHistory", "rawDistance", "4"));
        Assert.True(Has(rows, "pageHistory", "observedFetchGaps", "1"));
        Assert.DoesNotContain(
            rows,
            r => r.Kind == "anchorHistory" && r.Values.ContainsKey("removed")
        );
        Assert.True(Has(next.Study, "siteHistory", "urlCount", "1"));
        Assert.Contains(
            DiffBuilder.Compare(first, next).Changed,
            r => r.Field == "phase2.bodyHash"
        );
        var final = Run(5, "mobile", "0f", false, false);
        PhaseTwoHistory.Apply(final, [first]);
        Assert.True(Has(final.Pages[0].Study, "anchorHistory", "removed", "true"));
    }

    [Fact]
    public void Alternate_time_is_an_observation_bound_and_skips_unverified_samples()
    {
        RunSnapshot Capture(int day, string language, bool capped = false)
        {
            var page = Page();
            page.Document!.Raw!.SampleLimitReached = capped;
            var fp = EvidenceRecord.At("fingerprint", page.Url, "raw");
            fp.Put("comparison", "mobile");
            fp.Put("complete", true);
            var alt = EvidenceRecord.At("alternate", Site.AbsoluteUri, "raw HTML");
            alt.Put("url", Site.AbsoluteUri);
            alt.Put("language", language);
            page.Study.AddRange([fp, alt]);
            return new() { StartUrl = page.Url, Host = Site.Host, Pages = [page],
                PhaseTwoVersion = PhaseTwoCatalog.Version, CrawledAt = new(2025, 1, day, 0, 0, 0, TimeSpan.Zero) };
        }
        var initial = Capture(1, "en");
        var partial = Capture(2, "fr", true);
        var later = Capture(3, "fr");
        var current = Capture(4, "fr");
        PhaseTwoHistory.Apply(later, [partial]);
        Assert.DoesNotContain(later.Pages[0].Study, r => r.Values.ContainsKey("lastModifiedMs"));
        PhaseTwoHistory.Apply(current, [initial, partial, later]);
        var values = Assert.Single(current.Pages[0].Study, r => r.Kind == "alternate").Values;
        Assert.Equal(initial.CrawledAt.ToUnixTimeMilliseconds().ToString(), values["lastModifiedAfterMs"]);
        Assert.Equal(later.CrawledAt.ToUnixTimeMilliseconds().ToString(), values["lastModifiedMs"]);
    }

    [Fact]
    public async Task Only_eligible_assets_consume_the_twelve_request_budget()
    {
        var doc = new DocumentEvidence();
        foreach (var i in Enumerable.Range(0, 13))
        {
            doc.ImageOccurrences.Add(new($"https://elsewhere.example/{i}", "", null, null, null, null, null));
            doc.ImageOccurrences.Add(new($"https://wash.example/{i}/denied", "", null, null, null, null, null));
        }
        foreach (var i in Enumerable.Range(0, 13))
            doc.ImageOccurrences.Add(new($"https://wash.example/{i}.png", "", null, null, null, null, null));
        using var handler = new AssetHttp([]);
        using var http = new HttpClient(handler);
        await AssetCollector.CollectAsync(http, new Robots(), Site, new() { Raw = doc }, "fixture-agent", default);
        Assert.Equal(12, handler.Calls);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"https://wash.example/{i}.png"),
            doc.Study.Where(r => r.Kind == "asset").Select(r => r.Subject));
    }

    [Fact]
    public async Task Only_complete_authorized_image_bytes_produce_dimensions_or_hashes()
    {
        var doc = new DocumentEvidence();
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aNmkAAAAASUVORK5CYII="
        );
        foreach (var u in new[] { "img.png", "cap.png", "denied", "https://other.example/img.png" })
            doc.ImageOccurrences.Add(
                new(new Uri(Site, u).AbsoluteUri, "", null, null, null, null, null)
            );
        using var handler = new AssetHttp(png);
        using var http = new HttpClient(handler);
        await AssetCollector.CollectAsync(
            http,
            new Robots(),
            Site,
            new() { Raw = doc },
            "fixture-agent",
            default
        );
        Assert.Equal(2, handler.Calls);
        Assert.True(Has(doc.Study, "asset", "height", "1"));
        Assert.True(Has(doc.Study, "asset", "width", "1"));
        Assert.True(Has(doc.Study, "asset", "state", "capped"));
        var capped = Assert.Single(
            doc.Study,
            r => r.Kind == "asset" && r.Subject.EndsWith("cap.png")
        );
        Assert.False(capped.Values.ContainsKey("sha256"));
        var cues = AssetCollector.Captions(
            Encoding.UTF8.GetBytes(
                "WEBVTT\n\n00:01.250 --> 00:02.500\nHi there\n\n00:03.000 --> 00:04.000\n<b>Bye</b>"
            ),
            "captions",
            "en",
            "movie"
        );
        Assert.Equal(2, cues.Count);
        Assert.Equal("1250", cues[0].Values["startMs"]);
        Assert.Equal("9", cues[1].Values["charOffset"]);
    }

    private sealed class Robots : IRobotsPolicy
    {
        public bool IsAllowed(Uri uri) => !uri.LocalPath.EndsWith("/denied");

        public IReadOnlyList<string> Sitemaps => [];
    }

    private sealed class AssetHttp(byte[] png) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken ct
        )
        {
            Calls++;
            Assert.Equal("fixture-agent", req.Headers.UserAgent.ToString());
            var bytes =
                req.RequestUri!.LocalPath == "/cap.png" ? new byte[AssetCollector.Limit + 1] : png;
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            );
        }
    }
}
