using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class ChromeRecycleTests
{
    [Theory]
    [InlineData("Timeout of 180000 ms exceeded")]
    [InlineData("Protocol error (Target.createTarget): Target closed")]
    [InlineData("Session closed. Most likely the page has been closed.")]
    [InlineData("Browser closed.")]
    public void Hung_failures_are_the_ones_that_mean_Chrome_stopped_responding(string error)
        => Assert.True(ChromeRecycle.IsHungFailure(error));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Navigation timeout of 30000 ms exceeded")]
    [InlineData("net::ERR_CONNECTION_TIMED_OUT")]
    public void Ordinary_navigation_failures_do_not_count_as_a_hung_browser(string? error)
        => Assert.False(ChromeRecycle.IsHungFailure(error));

    [Fact]
    public void Combined_navigation_and_protocol_failures_still_count_as_hung()
        => Assert.True(ChromeRecycle.IsHungFailure(
            "Navigation timeout of 30000 ms exceeded; Timeout of 180000 ms exceeded"));

    [Fact]
    public void Restart_after_the_configured_page_count_or_hung_streak()
    {
        Assert.False(ChromeRecycle.ShouldRestart(1999, 0, 2000, 3));
        Assert.True(ChromeRecycle.ShouldRestart(2000, 0, 2000, 3));
        Assert.True(ChromeRecycle.ShouldRestart(10, 3, 2000, 3));
        Assert.False(ChromeRecycle.ShouldRestart(5000, 10, 0, 0));
    }
}
