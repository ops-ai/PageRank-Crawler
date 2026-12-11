using System.Collections.Concurrent;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Tests;

public class FrontierTests
{
    [Fact]
    public async Task Workers_finish_when_the_queue_drains()
    {
        var frontier = new Frontier(maxPages: 500, maxDepth: 4, maxPerPattern: 500);
        Assert.True(frontier.TryEnqueue("https://example.com/", 0, "/"));
        var seen = new ConcurrentBag<string>();

        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (true)
            {
                if (!frontier.TryDequeue(out var item))
                {
                    if (frontier.IsFinished)
                        break;
                    await Task.Delay(1);
                    continue;
                }

                try
                {
                    seen.Add(item.Url);
                    if (item.Depth < 3)
                    {
                        frontier.TryEnqueue(item.Url + "a", item.Depth + 1, "/branch");
                        frontier.TryEnqueue(item.Url + "b", item.Depth + 1, "/branch");
                    }
                }
                finally
                {
                    frontier.Complete();
                }
            }
        })).ToArray();

        await Task.WhenAll(workers);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Contains("https://example.com/", seen);
        Assert.True(frontier.IsFinished);
    }

    [Fact]
    public void Caps_pages_and_repeated_patterns()
    {
        var frontier = new Frontier(maxPages: 2, maxDepth: 3, maxPerPattern: 2);
        Assert.True(frontier.TryEnqueue("https://example.com/a", 0, "/p"));
        Assert.True(frontier.TryEnqueue("https://example.com/b", 0, "/p"));
        Assert.False(frontier.TryEnqueue("https://example.com/c", 0, "/p"));
        Assert.False(frontier.TryEnqueue("https://example.com/a", 0, "/p"));

        var stats = frontier.Patterns().Single();
        Assert.Equal(3, stats.Discovered);
        Assert.Equal(0, stats.Crawled);
    }
}
