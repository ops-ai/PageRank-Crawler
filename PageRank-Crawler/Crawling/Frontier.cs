using System.Collections.Concurrent;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

public sealed record WorkItem(string Url, int Depth, string Pattern);

public sealed class Frontier
{
    private readonly ConcurrentQueue<WorkItem> _queue = new();
    private readonly ConcurrentDictionary<string, byte> _seen = new();
    private readonly Dictionary<string, int> _discovered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _crawled = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _inFlight;
    private int _accepted;
    private readonly int _maxPages;
    private readonly int _maxDepth;
    private readonly int _maxPerPattern;

    public Frontier(int maxPages, int maxDepth, int maxPerPattern)
    {
        _maxPages = Math.Max(1, maxPages);
        _maxDepth = Math.Max(0, maxDepth);
        _maxPerPattern = Math.Max(1, maxPerPattern);
    }

    public bool TryEnqueue(string url, int depth, string pattern)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        lock (_gate)
        {
            if (!_seen.TryAdd(url, 0))
                return false;

            _discovered[pattern] = _discovered.GetValueOrDefault(pattern) + 1;
            if (depth > _maxDepth || _discovered[pattern] > _maxPerPattern || _accepted >= _maxPages)
                return false;

            _accepted++;
            _queue.Enqueue(new WorkItem(url, depth, pattern));
            return true;
        }
    }

    public void MarkSeen(string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
            _seen.TryAdd(url, 0);
    }

    public bool TryDequeue(out WorkItem item)
    {
        lock (_gate)
        {
            if (!_queue.TryDequeue(out item!))
                return false;

            _inFlight++;
            _crawled[item.Pattern] = _crawled.GetValueOrDefault(item.Pattern) + 1;
            return true;
        }
    }

    public void Complete()
    {
        lock (_gate)
            _inFlight--;
    }

    public bool IsFinished
    {
        get
        {
            lock (_gate)
                return _inFlight == 0 && _queue.IsEmpty;
        }
    }

    public IReadOnlyList<PatternStat> Patterns()
    {
        lock (_gate)
        {
            return _discovered
                .Select(pair => new PatternStat
                {
                    Pattern = pair.Key,
                    Discovered = pair.Value,
                    Crawled = _crawled.GetValueOrDefault(pair.Key)
                })
                .OrderByDescending(stat => stat.Discovered)
                .ToList();
        }
    }
}
