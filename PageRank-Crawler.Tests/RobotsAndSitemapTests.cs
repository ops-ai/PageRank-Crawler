using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class RobotsAndSitemapTests
{
    [Fact]
    public void Longest_match_wins_and_allow_breaks_a_tie()
    {
        var policy = RobotsPolicy.Parse("""
            User-agent: Googlebot
            Disallow: /private
            Allow: /private/public

            User-agent: *
            Disallow: /
            """);

        Assert.True(policy.IsAllowed(new Uri("https://example.com/private/public")));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/private/secret")));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/open")));
    }

    [Fact]
    public void Equal_length_allow_beats_disallow_and_dollar_anchors_the_end()
    {
        var policy = RobotsPolicy.Parse("""
            User-agent: *
            Disallow: /fish
            Allow: /fish
            Disallow: /*.pdf$
            """);

        Assert.True(policy.IsAllowed(new Uri("https://example.com/fish/salmon")));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/file.pdf")));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/file.pdf?x=1")));
    }

    [Fact]
    public void Reads_sitemap_urls_from_an_index_and_a_urlset()
    {
        const string index = """
            <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <sitemap><loc>https://example.com/a.xml</loc></sitemap>
            </sitemapindex>
            """;
        const string urlset = """
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc>https://example.com/wash</loc></url>
            </urlset>
            """;

        Assert.True(SitemapReader.IsIndex(index));
        Assert.False(SitemapReader.IsIndex(urlset));
        Assert.Equal("https://example.com/a.xml", SitemapReader.ParseLocs(index).Single());
        Assert.Equal("https://example.com/wash", SitemapReader.ParseLocs(urlset).Single());
    }
}
