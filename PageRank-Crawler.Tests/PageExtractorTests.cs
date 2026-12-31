using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class PageExtractorTests
{
    private readonly UrlNormalizer _normalizer = new(new Uri("https://example.com/"));

    [Fact]
    public void Raw_anchors_fall_back_to_name_but_prefer_an_explicit_id()
    {
        const string html = """<a name="one"></a><a name="two" id=""></a><a name="old" id="new"></a>""";
        var page = PageExtractor.FromHtml(html, new Uri("https://example.com/"));
        Assert.Equal(new[] { "one", "two", "new" }, page.Evidence!.NamedAnchors);
    }

    [Fact]
    public void Raw_html_extracts_the_signals_google_reads()
    {
        const string html = """
            <html>
              <head>
                <title>Book shop</title>
                <meta name="description" content="Open daily">
                <meta name="robots" content="noindex, nofollow">
                <link rel="canonical" href="/target">
                <script type="application/ld+json">{"@type":"LocalBusiness","name":"Example"}</script>
                <script>var secret = "not visible secret note";</script>
              </head>
              <body>
                <header><nav><a href="/locations">Find a shop</a></nav></header>
                <main>
                  <h1>Book shop</h1>
                  <h2>Hours</h2>
                  <img alt="Front entrance" src="/entrance.jpg">
                  <a href="mailto:hi@example.com">Email</a>
                  <a href="https://maps.google.com/place">Map</a>
                </main>
              </body>
            </html>
            """;

        var page = PageExtractor.FromHtml(html, new Uri("https://example.com/locations/dallas"));

        Assert.Equal("Book shop", page.Title);
        Assert.Equal("Open daily", page.MetaDescription);
        Assert.Equal("noindex, nofollow", page.MetaRobots);
        Assert.Equal("https://example.com/target", page.Canonical);
        Assert.Equal("Book shop", page.H1);
        Assert.Contains("Hours", page.Headings);
        Assert.Contains("LocalBusiness", page.JsonLdTypes);
        Assert.Contains("Front entrance", page.ImgAlts);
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

    [Fact]
    public void Collapses_runs_of_spaces_and_line_breaks_in_visible_text()
    {
        const string html = "<html><body><p>Book\n\n  shop\topen</p></body></html>";
        var page = PageExtractor.FromHtml(html, new Uri("https://example.com/"));
        Assert.Equal("Book shop open", page.VisibleText);
    }
}
