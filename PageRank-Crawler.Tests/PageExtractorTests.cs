using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class PageExtractorTests
{
    private readonly UrlNormalizer _normalizer = new(new Uri("https://example.com/"));

    [Fact]
    public void Raw_html_extracts_the_signals_google_reads()
    {
        const string html = """
            <html>
              <head>
                <title>Express wash</title>
                <meta name="description" content="Fast wash">
                <meta name="robots" content="noindex, nofollow">
                <link rel="canonical" href="/target">
                <script type="application/ld+json">{"@type":"LocalBusiness","name":"EWC"}</script>
                <script>var secret = "not visible car wash";</script>
              </head>
              <body>
                <header><nav><a href="/locations">Find a wash</a></nav></header>
                <main>
                  <h1>Express wash</h1>
                  <h2>Memberships</h2>
                  <img alt="Tunnel entrance" src="/tunnel.jpg">
                  <a href="mailto:hi@example.com">Email</a>
                  <a href="https://maps.google.com/place">Map</a>
                </main>
              </body>
            </html>
            """;

        var page = PageExtractor.FromHtml(html, new Uri("https://example.com/locations/dallas"));

        Assert.Equal("Express wash", page.Title);
        Assert.Equal("Fast wash", page.MetaDescription);
        Assert.Equal("noindex, nofollow", page.MetaRobots);
        Assert.Equal("https://example.com/target", page.Canonical);
        Assert.Equal("Express wash", page.H1);
        Assert.Contains("Memberships", page.Headings);
        Assert.Contains("LocalBusiness", page.JsonLdTypes);
        Assert.Contains("Tunnel entrance", page.ImgAlts);
        Assert.DoesNotContain("not visible", page.VisibleText);
        Assert.Contains(page.Links, link => link.Href == "https://example.com/locations" && link.Region == "nav");
        Assert.Contains(page.Links, link => link.Href == "https://maps.google.com/place" && link.Region == "main");
        Assert.DoesNotContain(page.Links, link => link.Href.StartsWith("mailto:", StringComparison.Ordinal));
    }

    [Fact]
    public void Aggregated_links_keep_one_edge_and_prefer_a_followed_main_link()
    {
        var page = new ExtractedPage
        {
            Links =
            [
                new ExtractedLink { Href = "https://example.com/a", Text = "Footer", Rel = "nofollow", Region = "footer" },
                new ExtractedLink { Href = "https://example.com/a", Text = "Story", Rel = "", Region = "main" },
                new ExtractedLink { Href = "mailto:hi@example.com", Text = "Email", Region = "main" }
            ]
        };

        var links = PageExtractor.AggregateLinks("https://example.com/", page, page, pageNofollow: false, _normalizer);

        var link = Assert.Single(links);
        Assert.Equal("https://example.com/a", link.To);
        Assert.False(link.Nofollow);
        Assert.Equal("main", link.Region);
        Assert.Equal(1, link.Weight);
        Assert.Equal(2, link.Count);
        Assert.True(link.InRawHtml);
    }

    [Fact]
    public void Recognizes_none_as_noindex_and_nofollow()
    {
        Assert.True(PageExtractor.HasDirective("none", "noindex"));
        Assert.True(PageExtractor.HasDirective("NoFollow", "nofollow"));
    }
}
