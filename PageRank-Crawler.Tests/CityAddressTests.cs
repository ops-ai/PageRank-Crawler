using PageRank_Crawler.Crawling;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class CityAddressTests
{
    private static StoreSite Assess(string branch, bool owner)
    {
        var run = ReportFixtures.Run();
        var page = new SnapshotPage
        {
            Url = ReportFixtures.Site + "/shop", Canonical = ReportFixtures.Site + "/shop",
            StatusCode = 200, Indexable = true
        };
        var html = $$"""
            <script type="application/ld+json">{"@type":"Organization","name":"Books",
                "address":{"@type":"PostalAddress","streetAddress":"1 Main","addressLocality":"HQ",
                    "addressRegion":"OH","addressCountry":"US"} }</script>
            {{branch}}
            """;
        var raw = PageExtractor.FromHtml(html, new Uri(page.Url)).Evidence!;
        page.Document = new() { Raw = raw };
        PublisherAnalysis.Analyze(page, raw, raw.Study, null);
        if (owner) page.Study.Add(new() { Kind = "owner", Values = new() { ["locationId"] = "branch" } });
        run.Pages.Add(page);
        return Assert.Single(StoreCoverage.Build(run, new(), cities: true));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("<script type='application/ld+json'>{\"@type\":\"Store\",\"name\":\"Books\"}</script>", false)]
    public void Branch_cannot_inherit_corporate_address(string branch, bool owner)
    {
        var site = Assess(branch, owner);
        Assert.False(site.Eligible);
        Assert.Null(site.Market);
    }

    [Fact]
    public void Structured_branch_address_remains_usable_with_sitewide_organization()
    {
        var site = Assess("""
            <script type="application/ld+json">{"@type":"Store","name":"Downtown Books",
                "address":{"@type":"PostalAddress","streetAddress":"2 Local","addressLocality":"Oak Hill",
                    "addressRegion":"OH","addressCountry":"US"} }</script>
            """, true);
        Assert.True(site.Eligible, site.Reason);
        Assert.Equal("OAK HILL", site.Market?.City);
        Assert.DoesNotContain("1 Main", site.Address);
    }
}
