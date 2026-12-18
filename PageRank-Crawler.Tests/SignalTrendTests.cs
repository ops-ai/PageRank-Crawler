using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class SignalTrendTests
{
    private const string Root = "https://example.org/";
    private const string A = Root + "locations/brand/a", B = Root + "locations/brand/b";

    private static RunSnapshot Crawl(int day, params string[] missingHeadings)
    {
        var run = new RunSnapshot
        {
            Host = "example.org", StartUrl = Root, CrawledAt = new(2026, 12, day, 0, 0, 0, TimeSpan.Zero),
            Limits = new(100, 10, 10, 100, false, false)
        };
        foreach (var url in new[] { A, B })
        {
            var missing = missingHeadings.Contains(url);
            run.Pages.Add(new()
            {
                Url = url, StatusCode = 200, Indexable = true, Title = url, H1 = missing ? "" : url,
                Document = new() { Rendered = new() }
            });
            if (missing) run.Issues.Add(new() { Code = "missing-h1", Url = url });
        }
        return run;
    }

    private static HistoryRow Compare(RunSnapshot current, params RunSnapshot[] prior) =>
        Assert.Single(FindingHistory.Compare(current, prior));

    [Fact]
    public void Trends_measure_distinct_affected_pages_and_verified_swaps()
    {
        var first = Crawl(1, A);
        var both = Crawl(2, A, B);
        both.Issues.Add(both.Issues[0]);
        Assert.Equal("Unknown", SignalTrend.Describe(null));
        Assert.Equal("Baseline", SignalTrend.Describe(Compare(first)));
        Assert.Equal("New", SignalTrend.Describe(Compare(both, Crawl(1))));
        Assert.Equal("Worsening", SignalTrend.Describe(Compare(both, first)));
        Assert.Equal("Improving", SignalTrend.Describe(Compare(Crawl(3, B), both)));
        Assert.Equal("Unchanged", SignalTrend.Describe(Compare(Crawl(3, A), first)));
        Assert.Equal("Changed mix", SignalTrend.Describe(Compare(Crawl(3, B), first)));
        Assert.Equal("Resolved", SignalTrend.Describe(Compare(Crawl(3), both)));
        Assert.Equal("Regression", SignalTrend.Describe(Compare(Crawl(3, A), first, Crawl(2))));
    }

    [Fact]
    public void A_page_first_crawled_today_does_not_establish_an_increase()
    {
        var old = Crawl(1, A);
        old.Pages.RemoveAt(1);
        var row = Compare(Crawl(2, A, B), old);
        Assert.Equal(2, row.ObservedPages);
        Assert.Null(row.NetChange);
        Assert.Equal("Partial", SignalTrend.Describe(row));
        Assert.Contains("prior", row.ScopeNote);
    }

    [Fact]
    public void A_skipped_or_changed_capture_cannot_establish_progress()
    {
        var old = Crawl(1, A, B);
        var next = Crawl(2, A);
        next.Pages.RemoveAt(1);
        Assert.Equal("Partial", SignalTrend.Describe(Compare(next, old)));
        next.Pages.Clear();
        next.Issues.Clear();
        Assert.Equal("Unknown", SignalTrend.Describe(Compare(next, old)));
        next = Crawl(2, A);
        next.Pages[0].Document = new() { Raw = new() };
        Assert.Equal("Partial", SignalTrend.Describe(Compare(next, old)));
        next = Crawl(2);
        next.StartUrl = Root + "elsewhere";
        Assert.Empty(FindingHistory.Compare(next, [old]));
        Assert.Equal("Baseline", SignalTrend.Describe(Compare(Crawl(3, A), next)));
    }

    private static RunSnapshot Measured(int day)
    {
        var run = Crawl(day);
        foreach (var page in run.Pages)
        {
            page.Http = new() { Status = 200, BodyTruncated = false, TextTruncated = false };
            page.Document = new()
            {
                Raw = new(), Rendered = new() { DescriptionCaptureTruncated = false },
                BrowserUrl = page.Url, TokenComparisonPartial = false
            };
            page.Diagnostics = new() { Template = "/locations/{store}", Measures = new() { ["visibleTextUtf16Length"] = 500 } };
            page.RawWordCount = page.WordCount = 120;
        }
        return run;
    }

    [Fact]
    public void Cluster_requires_complete_comparable_peer_captures()
    {
        var old = Measured(1);
        old.Pages[0].MetaDescription = old.Pages[1].MetaDescription = "Shared location copy";
        var next = Measured(2);
        next.Pages[0].MetaDescription = "Shared location copy";
        next.Pages[1].MetaDescription = "Useful local details";
        Assert.Equal("Resolved", SignalTrend.Describe(Compare(next, old)));
        next.Pages[1].Document!.Rendered!.DescriptionCaptureTruncated = true;
        Assert.Equal("Unverified", Compare(next, old).Status);
        next.Pages[1].Document!.Rendered!.DescriptionCaptureTruncated = false;
        next.Limits = next.Limits! with { MaxDepth = 1 };
        Assert.Equal("Unverified", Compare(next, old).Status);
        next.Pages.RemoveAt(1);
        Assert.Equal("Unverified", Compare(next, old).Status);
    }

    [Fact]
    public void Template_findings_track_each_page_and_do_not_clear_without_a_render()
    {
        var old = Measured(1);
        old.Pages[0].WordCount = old.Pages[1].WordCount = 15;
        var next = Measured(2);
        next.Pages[0].WordCount = 15;
        Assert.Equal("Improving", SignalTrend.Describe(Compare(next, old)));
        next.Pages[1].Document!.Rendered = null;
        var partial = Compare(next, old);
        Assert.Equal(B, Assert.Single(partial.Unverified));
        Assert.Equal("Partial", SignalTrend.Describe(partial));
    }

    [Fact]
    public void Crux_requires_fresh_same_device_url_and_metric_on_each_page()
    {
        var old = Crawl(1);
        var end = new DateOnly(2026, 11, 28);
        var slow = new Imports.CruxObservation(A, A, "URL", "PHONE", end.AddDays(-27), end, null, null, 5500);
        old.OptionalImports = new() { Crux = [slow, slow with { Page = B, Subject = B }] };
        var next = Crawl(2);
        Assert.Equal("Unverified", Compare(next, old).Status);
        var fresh = slow with { PeriodStart = slow.PeriodStart.AddDays(1), PeriodEnd = end.AddDays(1) };
        var good = fresh with { Page = B, Subject = B, LcpP75Ms = 1000 };
        next.OptionalImports = new() { Crux = [fresh, good] };
        Assert.Equal("Improving", SignalTrend.Describe(Compare(next, old)));
        foreach (var unsuitable in new[] { good with { FormFactor = "DESKTOP" }, good with { Scope = "origin" },
            good with { LcpP75Ms = null, InpP75Ms = 150 }, good with { PeriodEnd = end } })
        {
            next.OptionalImports.Crux[1] = unsuitable;
            var partial = Compare(next, old);
            Assert.Equal(B, Assert.Single(partial.Unverified));
            Assert.Equal("Partial", SignalTrend.Describe(partial));
        }
        next.OptionalImports.Crux[1] = good;
        next.Pages.RemoveAt(1);
        Assert.Equal("Partial", SignalTrend.Describe(Compare(next, old)));
        var recopy = Crawl(3);
        recopy.OptionalImports = old.OptionalImports;
        Assert.Equal("Partial", SignalTrend.Describe(Compare(recopy, old)));
    }

    [Fact]
    public void A_missing_alternate_export_cannot_stand_in_for_a_return_link()
    {
        static RunSnapshot Pair(int day)
        {
            var run = Measured(day);
            run.Pages[0].Diagnostics!.Alternates.Add(new("fr", null, B, "return link not observed"));
            var link = Evidence.EvidenceRecord.At("alternate", B, "rendered DOM");
            link.Put("language", "fr");
            run.Pages[0].Study.Add(link);
            return run;
        }
        var old = Pair(1);
        var next = Pair(2);
        next.Pages[0].Study.Clear();
        Assert.Equal("Unverified", Compare(next, old).Status);
        next = Pair(2);
        var back = Evidence.EvidenceRecord.At("alternate", A, "sitemap");
        back.Put("language", "en");
        next.Pages[1].Study.Add(back);
        Assert.Equal("Resolved", Compare(next, old).Status);
        next.Pages[1].Document!.Rendered = null;
        Assert.Equal("Unverified", Compare(next, old).Status);
    }
}
