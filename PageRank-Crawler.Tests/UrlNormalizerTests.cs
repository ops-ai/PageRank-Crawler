using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class UrlNormalizerTests
{
    private readonly UrlNormalizer _normalizer = new(new Uri("https://Example.com/start"), ["utm_source", "gclid"], ["www.example.com"]);

    [Theory]
    [InlineData("https://Example.com/Path", "https://example.com/Path")]
    [InlineData("https://example.com/Path#section", "https://example.com/Path")]
    [InlineData("https://example.com/Path?utm_source=ad&b=2&a=1", "https://example.com/Path?a=1&b=2")]
    [InlineData("/locations/Dallas/", "https://example.com/locations/Dallas/")]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("mailto:hello@example.com", null)]
    [InlineData("tel:+15551212", null)]
    public void Normalizes_scheme_host_query_and_drops_non_http(string input, string? expected)
    {
        Assert.Equal(expected, _normalizer.Normalize(input));
    }

    [Fact]
    public void Keeps_a_non_default_port()
    {
        var normalizer = new UrlNormalizer(new Uri("http://127.0.0.1:54321/"));
        Assert.Equal("http://127.0.0.1:54321/shop", normalizer.Normalize("http://127.0.0.1:54321/shop"));
    }

    [Fact]
    public void Keeps_the_trailing_slash_so_both_forms_stay_distinct()
    {
        Assert.Equal("https://example.com/locations/dallas/", _normalizer.Normalize("https://example.com/locations/dallas/"));
        Assert.NotEqual(_normalizer.Normalize("/locations/dallas"), _normalizer.Normalize("/locations/dallas/"));
    }

    [Fact]
    public void Treats_aliases_as_internal_and_other_hosts_as_external()
    {
        Assert.True(_normalizer.IsInternal("https://www.example.com/a"));
        Assert.False(_normalizer.IsInternal("https://maps.google.com/a"));
    }

    [Fact]
    public void Templates_collapse_ids_and_query_values()
    {
        Assert.Equal("/locations/{id}?color&size", _normalizer.Template("https://example.com/locations/42?size=l&color=red"));
    }
}
