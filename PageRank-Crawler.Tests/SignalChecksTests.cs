using PageRank_Crawler.Evidence;
using PageRank_Crawler.Imports;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class SignalChecksTests
{
    private static SnapshotPage Page(string path, string text = "Welcome to the car wash") => new()
    {
        Url = Site + path, StatusCode = 200, Indexable = true, Canonical = Site + path,
        Http = new() { Status = 200, BodyTruncated = false, TextTruncated = false },
        Document = new()
        {
            Raw = new(), Rendered = new() { DescriptionCaptureTruncated = false },
            BrowserUrl = Site + path, TokenComparisonPartial = false
        },
        Diagnostics = new()
        {
            TextSample = text, Measures = { ["visibleTextUtf16Length"] = text.Length },
            Template = "/store/{id}"
        },
        WordCount = text.Split(' ').Length, RawWordCount = text.Split(' ').Length
    };

    [Fact]
    public void Loss_requires_large_drop_between_successful_captures_at_the_same_address()
    {
        var run = Run();
        run.Pages = [Page("/store/1"), Page("/store/2")];
        foreach (var page in run.Pages) page.RawWordCount = 150;
        var loss = Assert.Single(SignalChecks.Build(run));
        Assert.Equal("rendered-content-loss", loss.Family);
        Assert.Equal(2, loss.PageCount);
        Assert.All(loss.Evidence, e =>
        {
            Assert.Contains("150", e.Value);
            Assert.Equal(run.CrawledAt, e.ObservedAt);
            Assert.NotEmpty(e.Limit);
        });
        run.Pages[0].Document!.BrowserUrl = Site + "/login";
        run.Pages[1].Document!.TokenComparisonPartial = true;
        Assert.Empty(SignalChecks.Build(run));
    }

    [Fact]
    public void Only_a_change_in_noindex_meaning_counts()
    {
        var run = Run();
        var page = Page("/store/1");
        run.Pages.Add(page);
        page.RawMetaRobots = "none";
        page.MetaRobots = "nofollow, noindex";
        Assert.Empty(SignalChecks.Build(run));
        page.MetaRobots = "index";
        Assert.Equal("rendered-noindex-change", Assert.Single(SignalChecks.Build(run)).Family);
        page.XRobotsTag = "noindex";
        Assert.Empty(SignalChecks.Build(run));
        page.XRobotsTag = "";
        page.Document!.Rendered = null;
        Assert.Empty(SignalChecks.Build(run));
    }

    [Fact]
    public void Description_groups_preserve_original_values_and_exclude_incomplete_pages()
    {
        var run = Run();
        var a = Page("/a");
        var b = Page("/b");
        run.Pages = [a, b, Page("/c")];
        a.MetaDescription = "Open  all day";
        b.MetaDescription = "open all DAY";
        var result = Assert.Single(SignalChecks.Build(run));
        Assert.Equal("repeated-description", result.Family);
        Assert.Equal("open all day", result.Subject);
        Assert.Equal([a.MetaDescription, b.MetaDescription], result.Evidence.Select(e => e.Value));
        b.Document!.Rendered!.DescriptionCaptureTruncated = true;
        Assert.Empty(SignalChecks.Build(run));
        b.Document.Rendered.DescriptionCaptureTruncated = false;
        a.Indexable = false;
        Assert.Empty(SignalChecks.Build(run));
    }

    [Fact]
    public void Alternate_requires_two_complete_documents_and_honors_sitemap_return()
    {
        var run = Run();
        var source = Page("/en");
        var target = Page("/fr");
        run.Pages = [source, target];
        var alt = EvidenceRecord.At("alternate", target.Url, "rendered DOM");
        alt.Put("language", "fr");
        source.Study.Add(alt);
        source.Diagnostics!.Alternates.Add(new("fr", null, target.Url, "return link not observed"));
        target.Diagnostics!.Alternates.Add(new("es", null, Site + "/es", "unobserved"));
        var finding = Assert.Single(SignalChecks.Build(run));
        Assert.Equal("hreflang-return-link", finding.Family);
        Assert.Equal(target.Url, Assert.Single(finding.Evidence).TargetUrl);
        target.Document!.Rendered!.SampleLimitReached = true;
        Assert.Empty(SignalChecks.Build(run));
        target.Document.Rendered.SampleLimitReached = false;
        target.Study.Add(EvidenceRecord.At("alternate", source.Url, "sitemap"));
        Assert.Empty(SignalChecks.Build(run));
    }

    [Fact]
    public void Poor_metrics_are_scoped_to_exact_urls_devices_metrics_and_periods()
    {
        var run = Run();
        var page = Page("/store/1");
        run.Pages.Add(page);
        var start = new DateOnly(2025, 2, 1);
        var phone = new CruxObservation(page.Url, page.Url, "URL", "PHONE", start, start.AddDays(27), 0.25m, 500, 4000);
        var imports = run.OptionalImports = new()
        {
            Crux = [phone, phone with { Scope = "origin", Subject = Site, ClsP75 = 1 }]
        };
        Assert.Empty(SignalChecks.Build(run));
        imports.Crux = [phone with { ClsP75 = 0.26m, InpP75Ms = 501, LcpP75Ms = 4001 }];
        var results = SignalChecks.Build(run);
        Assert.Equal(["PHONE CLS", "PHONE INP", "PHONE LCP"], results.Select(f => f.Subject).Order());
        var prior = results.Single(f => f.Subject == "PHONE INP").Evidence.Single();
        Assert.False(SignalChecks.CanRecheckCrux(run, prior, true));
        var newer = phone with { PeriodStart = start.AddDays(28), PeriodEnd = start.AddDays(55) };
        imports.Crux = [newer with { InpP75Ms = null }, newer with { FormFactor = "DESKTOP" }];
        Assert.False(SignalChecks.CanRecheckCrux(run, prior, true));
        imports.Crux = [newer];
        Assert.True(SignalChecks.CanRecheckCrux(run, prior, true));
        Assert.False(SignalChecks.CanRecheckCrux(run, prior, false));
    }

    private static SnapshotPage Location(string path, string copy = "Find a wash in Columbus. Join today")
    {
        var page = Page("/locations/" + path, copy);
        var owner = EvidenceRecord.At("owner", page.Url, "owner location inventory");
        owner.Put("active", true);
        owner.Put("locationId", "212");
        owner.Put("brandId", "brand");
        var address = EvidenceRecord.At("address", page.Url, "JSON-LD");
        address.Put("locality", "Columbus");
        address.Put("region", "OH");
        address.Put("countryCode", "US");
        page.Study = [owner, address];
        var rendered = page.Document!.Rendered!;
        rendered.Regions.Add(new("main", copy));
        rendered.Anchors.Add(new() { Region = "main", Href = Site + "/join", Text = "Join today", TextByteLength = 10 });
        return page;
    }

    [Fact]
    public void Another_useful_store_page_cannot_resolve_an_unchanged_doorway_pair()
    {
        var old = Run();
        old.CrawledAt = old.CrawledAt.AddDays(-1);
        old.Pages = [Location("east"), Location("west")];
        var current = Run();
        current.Pages = [Location("east"), Location("west"), Location("central", "Free vacuums. Join today")];
        var row = Assert.Single(FindingHistory.Compare(current, [old]));
        Assert.Equal("Persistent", row.Status);
        Assert.Equal(2, row.ObservedPages);
    }

    [Fact]
    public void Generic_location_invitation_works_across_industries()
    {
        var run = Run();
        const string copy = "Find a gym in Columbus. Join today";
        run.Pages = [Location("east", copy), Location("west", copy)];
        var finding = Assert.Single(FindingBuilder.Build(run));
        Assert.Equal("location-doorway-review", finding.Family);
        Assert.Equal(WorkList.Review, finding.List);
        Assert.NotEmpty(finding.Id);
    }

    [Fact]
    public void Doorway_review_requires_a_cluster_with_one_verified_store_and_one_generic_funnel()
    {
        var run = Run();
        run.Pages.Add(Location("east"));
        Assert.Empty(SignalChecks.Build(run));
        run.Pages.Add(Location("west"));
        var result = Assert.Single(SignalChecks.Build(run));
        Assert.Equal("location-doorway-review", result.Family);
        Assert.Equal(WorkList.Review, result.List);
        Assert.Equal(2, result.PageCount);
        Assert.All(result.Evidence, e => Assert.Equal(Site + "/join", e.TargetUrl));
        Assert.True(SignalChecks.CanRecheckLocation(run.Pages[0], result.Subject));
        run.Pages[0].Study[0].Put("locationId", "321");
        Assert.False(SignalChecks.CanRecheckLocation(run.Pages[0], result.Subject));
        Assert.Empty(SignalChecks.Build(run));
    }

    [Theory]
    [InlineData("missing roster")]
    [InlineData("ambiguous")]
    [InlineData("other market")]
    [InlineData("address")]
    [InlineData("partial")]
    [InlineData("failed")]
    [InlineData("other checkout")]
    [InlineData("distinct copy")]
    [InlineData("service")]
    [InlineData("route")]
    [InlineData("unknown")]
    [InlineData("footer")]
    public void A_shared_template_is_insufficient(string change)
    {
        var copy = change switch
        {
            "service" => "Free vacuums at this store. Join today",
            "route" => "Take the next exit. Join today",
            "unknown" => "Wheel detailing available. Join today",
            _ => "Find a wash in Columbus. Join today"
        };
        var run = Run();
        var other = Location("west", change == "distinct copy" ? "Visit our outpost. Join today" : copy);
        run.Pages = [Location("east", copy), other];
        switch (change)
        {
            case "missing roster": other.Study.RemoveAt(0); break;
            case "ambiguous": other.Study.Add(other.Study[0]); break;
            case "other market": other.Study[1].Put("region", "IN"); break;
            case "address": other.Study[1].Put("street", "Branch Road"); break;
            case "partial": other.Diagnostics!.Measures["visibleTextUtf16Length"] += 1; break;
            case "failed": other.StatusCode = 503; break;
            case "footer": other.Document!.Rendered!.Anchors[0].Region = "footer"; break;
            case "other checkout": other.Document!.Rendered!.Anchors[0].Href += "?id=123"; break;
        }
        Assert.Empty(SignalChecks.Build(run));
    }
}
