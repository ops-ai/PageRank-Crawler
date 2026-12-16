using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Apis.Http;
using Google.Apis.SearchConsole.v1;
using Google.Apis.Services;
using Microsoft.Extensions.Logging.Abstractions;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class MappingEvidenceTests
{
    [Fact]
    public void Catalog_matches_the_pinned_phase_and_resolves_public_snapshot_members()
    {
        var rows = MappingCatalog.Rows;
        var keys = rows.Select(r => r.SourceKey).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(389, keys.Length);
        Assert.Equal(389, keys.Distinct().Count());
        Assert.Equal("2CD182DF6C7E6C69A13350E38D08E54193CA9D411836B6186107EABB7D9CFF0B",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys) + "\n"))));
        foreach (var row in rows)
        {
            if (row.SourceKey == "TrawlerSSLCertificateInfo.OCSPResponse")
            {
                Assert.Equal("unavailable", row.SnapshotEvidence);
                continue;
            }
            foreach (var path in row.SnapshotEvidence.Split(" | "))
            {
                var type = typeof(RunSnapshot);
                foreach (var name in path.Replace("{Raw,Rendered}", "Raw").Split('.'))
                {
                    if (type == typeof(Dictionary<string, double>)) break; // metric names are checked on crawled fixture pages
                    if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) type = type.GetGenericArguments()[0];
                    var member = type.GetProperty(name);
                    Assert.True(member != null, $"{row.SourceKey} points to missing {type.Name}.{name}");
                    type = member!.PropertyType;
                }
            }
        }
    }

    [Fact]
    public async Task Transport_distinguishes_compressed_decoded_and_capped_bodies()
    {
        var original = Encoding.UTF8.GetBytes("Café 你好");
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, true)) gzip.Write(original);
        using var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentEncoding.Add("gzip");
        var observed = new HttpObservation();
        Assert.Equal("Café 你好", await HttpCapture.ReadBodyAsync(content, observed, default));
        Assert.Equal(original.Length, observed.DecodedBytesRead);
        Assert.Equal(buffer.Length, observed.EncodedBytesRead!.Value);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), observed.BodySha256);
        Assert.NotEqual(observed.EncodedSha256, observed.BodySha256);
        Assert.False(observed.BodyTruncated);
        using var tooLarge = new ByteArrayContent(new byte[8_000_001]);
        var truncated = new HttpObservation();
        Assert.Equal(2_000_000, (await HttpCapture.ReadBodyAsync(tooLarge, truncated, default)).Length);
        Assert.True(truncated.BodyTruncated);
        Assert.True(truncated.TextTruncated);
        Assert.Null(truncated.BodySha256);
        Assert.Null(truncated.EncodedSha256);
        Assert.Equal(8_000_000, truncated.DecodedBytesRead);
    }

    [Fact]
    public void Filtered_headers_and_agent_scopes_preserve_the_evidence()
    {
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("Set-Cookie", "session=private");
        response.Headers.TryAddWithoutValidation("Content-Security-Policy", "script-src 'nonce-private'; frame-ancestors 'self'");
        response.Headers.TryAddWithoutValidation("X-Robots-Tag", "googlebot: none, max-snippet:3, otherbot: unavailable_after: Wed, 21 Oct 2026 07:28:00 GMT");
        var headers = HttpCapture.Headers(response.Headers);
        Assert.DoesNotContain("Set-Cookie", headers.Keys);
        Assert.Equal("//example.com/Case#f", EvidencePrivacy.StripUserInfo("//name:pass@example.com/Case#f"));
        Assert.Equal("https://example.com/Case", new UrlNormalizer(new Uri("https://example.com")).Normalize("https://name:pass@example.com/Case"));
        Assert.Equal(["frame-ancestors 'self'"], headers["Content-Security-Policy"]);
        var page = new SnapshotPage { Http = new HttpObservation { ResponseHeaders = headers } };
        var rules = DirectiveEvidence.Read(page);
        Assert.Contains(rules, r => r.Name == "noindex" && r.Agent == "googlebot");
        Assert.Contains(rules, r => r.Name == "max-snippet" && r.Value == "3" && r.Agent == "googlebot");
        Assert.Contains(rules, r => r.Agent == "otherbot" && r.Expiry == new DateTimeOffset(2026, 10, 21, 7, 28, 0, TimeSpan.Zero));
        Assert.Empty(DirectiveEvidence.Read(new SnapshotPage()));
    }

    [Fact]
    public void Raw_document_preserves_occurrences_and_unknown_layout()
    {
        var url = new Uri("https://example.co.uk/page");
        var page = PageExtractor.FromHtml("""
            <html lang="en-GB"><head><base href="/Assets/"><meta name="google-site-verification" content="secret">
            <link rel="alternate" hreflang="fr" href="Fr/"><meta property="al:ios:bundle_id" content="example.app"></head>
            <body><a href="Case#one">First</a><a href="Case#two"><img src="logo.jpg" alt="Mark"></a>
            <time datetime="2024-05-01">May 1</time>
            <script type="application/ld+json">{"@type":"BreadcrumbList","itemListElement":[{"item":{"@id":"Fr/"}}]}</script></body></html>
            """, url);
        var doc = page.Evidence!;
        Assert.Equal("en-GB", doc.Language);
        Assert.Equal(["Case#one", "Case#two"], doc.Anchors.Select(a => a.Literal));
        Assert.Equal("https://example.co.uk/Assets/Case#two", doc.Anchors[1].Href);
        Assert.Equal("https://example.co.uk/Assets/logo.jpg", Assert.Single(doc.Anchors[1].ImageUrls));
        Assert.Null(Assert.Single(doc.ImageOccurrences).Visible);
        Assert.DoesNotContain(doc.Metadata, m => m.Value == "secret");
        Assert.Equal("example.app", Assert.Single(doc.Metadata).Value);
        Assert.Equal("https://example.co.uk/Assets/Fr/", Assert.Single(doc.BreadcrumbTargets));
        Assert.Equal("2024-05-01", Assert.Single(doc.Dates).Value);
        Assert.Null(doc.MeanTokenFontPx);
    }

    [Fact]
    public void Domain_totals_count_repeated_anchors_across_subdomains()
    {
        const string from = "https://www.example.co.uk/", to = "https://shop.example.co.uk/Upper";
        var crawl = new CrawlResult { StartUrl = from, Pages = [
            new() { Url = from, StatusCode = 200, Document = new() { Raw = new() }, Links = [new() { From = from, To = to, Count = 2 }] },
            new() { Url = to, StatusCode = 200, Document = new() { Raw = new() } }
        ] };
        var page = new CrawlAnalyzer(new CrawlConfig()).Analyze(crawl, []).Pages.Single(p => p.Url == to);
        Assert.Equal(1, page.Diagnostics!.Measures["minDomainHomeOutdegree"]);
        Assert.Equal(2, page.Diagnostics.Measures["sameDomainIncomingOccurrences"]);
        Assert.Equal(0, page.Diagnostics.Measures["sameHostIncomingOccurrences"]);
    }

    [Theory]
    [InlineData("www.example.co.uk", "example.co.uk")]
    [InlineData("alpha.foo.ck", "alpha.foo.ck")]
    [InlineData("www.ck", "www.ck")]
    [InlineData("127.0.0.1", null)]
    [InlineData("co.uk", null)]
    public void Registrable_domains_use_the_pinned_suffix_rules(string host, string? expected)
        => Assert.Equal(expected, DomainNames.Registrable(host));

    [Fact]
    public void Gsc_import_distinguishes_absent_zero_and_unpaired_rows()
    {
        const string url = "https://example.com/Wash";
        var snapshot = new RunSnapshot { StartUrl = url, EvidenceVersion = MappingCatalog.Version,
            Pages = [new() { Url = url, Title = "Car Wash", MetaDescription = "Open today", StatusCode = 200,
                Document = new() { Raw = new() } }, new() { Url = url + "/other", StatusCode = 200 }] };
        var import = new GscImport { Pages = [new() { Url = url, Clicks = 0, Impressions = 10 }],
            Queries = [new() { Page = url, Query = "wash today", Impressions = 10 }, new() { Query = "unpaired", Impressions = 400 }],
            Breakdowns = [new("web","date","2025-01-01",url,0,10),new("web","date","2025-01-02",url,0,0),new("image","page",url,url,1,2)] };
        var normalizer = new UrlNormalizer(new Uri(url));
        GscInsights.Apply(snapshot, import, new GscConfig(), normalizer, []);
        Assert.True(snapshot.Pages[0].HasSearchPerformanceRow);
        Assert.Null(snapshot.Pages[1].HasSearchPerformanceRow);
        Assert.Equal("2025-01-01", snapshot.Pages[0].LastObservedImpressionDate);
        var matched = Assert.Single(snapshot.QueryCoverage);
        Assert.Equal(.5, matched.TitleFraction);
        Assert.Equal(1, matched.CombinedFraction);
        Assert.Equal(1, matched.UrlMatches);
        Assert.All(snapshot.TitleMatch, s => Assert.Equal(10, s.IncludedImpressions));
        GscInsights.Apply(snapshot, new GscImport(), new GscConfig(), normalizer, []);
        Assert.Null(snapshot.Pages[0].LastObservedImpressionDate);
        Assert.Null(snapshot.Pages[0].HasSearchPerformanceRow);
        Assert.Empty(snapshot.SearchBreakdowns);
        Assert.Empty(snapshot.TitleMatch);
    }

    [Fact]
    public async Task Gsc_api_uses_separate_aggregation_grains()
    {
        var handler = new ApiFixtureHandler();
        using var service = new SearchConsoleService(new BaseClientService.Initializer
        {
            GZipEnabled = false, HttpClientFactory = new FixtureClientFactory(handler), ApplicationName = "crawler-fixture"
        });
        var importer = new SearchConsoleImporter(new GscConfig { SiteUrl = "https://example.com/" }, NullLogger.Instance);
        var import = await importer.ImportFromServiceAsync(service, ["https://example.com/"], default);
        var check = Assert.Single(import.Inspections);
        Assert.Equal("MOBILE", check.CrawledAs);
        Assert.Equal("SUCCESSFUL", check.PageFetchState);
        Assert.NotNull(check.InspectedAt);
        Assert.Contains("image:page", handler.Grains);
        Assert.Contains("web:page,country",handler.Grains);
        Assert.Contains("web:page,device",handler.Grains);
        Assert.Contains("web:page,date",handler.Grains);
        Assert.Equal(50, import.TotalImpressions);
        Assert.Contains(import.Breakdowns, row => row.SearchType == "image" && row.Clicks == 2);
        Assert.Contains(import.Breakdowns, row => row.Dimension == "date" && row.Page == null && row.Impressions == 50);
    }

    [Fact]
    public void Missing_evidence_never_creates_a_diff_from_zero()
    {
        const string url = "https://example.com/";
        var before = new RunSnapshot { Pages = [new() { Url = url }] };
        var after = new RunSnapshot { EvidenceVersion = MappingCatalog.Version, Pages = [new() { Url = url,
            Diagnostics = new() { Representation = "rendered", Measures = new() { ["bodyTokens"] = 0 } } }] };
        Assert.Empty(DiffBuilder.Compare(before, after).Changed);
        before.EvidenceVersion = MappingCatalog.Version;
        before.Pages[0].Diagnostics = new() { Representation = "rendered", Measures = new() { ["bodyTokens"] = 3 } };
        Assert.Equal("0", Assert.Single(DiffBuilder.Compare(before, after).Changed).After);
        before.Pages[0].Diagnostics!.Representation = "raw";
        Assert.Empty(DiffBuilder.Compare(before, after).Changed);
    }

    [Fact]
    public void Occurrence_samples_are_bounded_without_erasing_graph_multiplicity()
    {
        var html = string.Concat(Enumerable.Repeat("<a href='/target#sample'>Sample</a>", DocumentCollector.Limit + 1));
        var source = new Uri("https://example.com/");
        var page = PageExtractor.FromHtml(html, source);
        Assert.True(page.Evidence!.SampleLimitReached);
        Assert.Equal(DocumentCollector.Limit, page.Evidence.Anchors.Count);
        var edge = Assert.Single(PageExtractor.AggregateLinks(source.AbsoluteUri, page, page, false, new UrlNormalizer(source)));
        Assert.Equal(DocumentCollector.Limit + 1, edge.Count);
    }

    private sealed class FixtureClientFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class ApiFixtureHandler : HttpMessageHandler
    {
        internal HashSet<string> Grains { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.Contains("urlInspection", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    """{"inspectionResult":{"indexStatusResult":{"crawledAs":"MOBILE","pageFetchState":"SUCCESSFUL"}}}""", Encoding.UTF8, "application/json") };
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var dims = json.RootElement.GetProperty("dimensions").EnumerateArray().Select(d => d.GetString()).ToArray();
            Grains.Add(json.RootElement.GetProperty("type").GetString() + ":" + string.Join(",", dims));
            var keys = dims.Select(d => d switch {
                "page" => "https://example.com/", "date" => "2025-01-01", "country" => "usa", "device" => "MOBILE", _ => "wash"
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                JsonSerializer.Serialize(new { rows = new[] { new { keys, clicks = 2, impressions = 50 } } }), Encoding.UTF8, "application/json") };
        }
    }
}
