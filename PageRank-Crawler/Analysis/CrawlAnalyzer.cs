using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

public sealed class CrawlAnalyzer(CrawlConfig config)
{
    public RunSnapshot Analyze(CrawlResult crawl, IReadOnlyCollection<string> keywords)
    {
        var sources = Crawling.PageSpillStore.Reload(crawl);
        var sourcePages = sources.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var snapshotPages = new List<SnapshotPage>(sources.Count);
        foreach (var source in sources)
        {
            var (indexable, reason) = Indexability.Classify(source);
            snapshotPages.Add(Map(source, indexable, reason, Indexability.Follow(source.Url, sourcePages, includeCanonical: true)));
        }

        var pages = snapshotPages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var links = sources.SelectMany(page => page.Links).ToList();
        CountLinks(snapshotPages, links);
        AssignClickDepth(snapshotPages, links, crawl.StartUrl);
        AssignPageRank(snapshotPages, links);

        var snapshot = new RunSnapshot
        {
            PhaseTwoVersion = Evidence.PhaseTwoCatalog.Version,
            PhaseTwoOptions = new(
                config.CaptureAssetMetadata,
                config.CaptureRuntimeMessages,
                config.CaptureNodeCreationStacks,
                config.CompareDesktopNavigation,
                !string.IsNullOrWhiteSpace(config.OwnerLocationFile)
            ),
            EvidenceVersion = Reporting.MappingCatalog.Version,
            Limits = new(config.MaxPages, config.MaxDepth, config.MaxPerPattern, Crawling.DocumentCollector.Limit, config.CompareDesktopNavigation, config.CaptureNetworkIdentity),
            Host = crawl.Host,
            StartUrl = crawl.StartUrl,
            CrawledAt = crawl.CrawledAt,
            Pages = snapshotPages,
            Links = links,
            Patterns = crawl.Patterns.ToList(),
            Duplicates = FindDuplicates(sources, pages),
            Keywords = keywords.Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            KeywordHits = KeywordAnalyzer.Analyze(sources, links, keywords)
        };

        var normalizer = new Crawling.UrlNormalizer(new Uri(crawl.StartUrl), config.IgnoredQueryParameters, config.HostAliases);
        SiteDiagnostics.Apply(snapshot, sources, pages, normalizer);
        CrossPageEvidence.Apply(snapshot, normalizer);
        ContentMeasures.Apply(sources, pages);
        Evidence.PhaseTwoAnalysis.Apply(snapshot, normalizer, config.OwnerLocationFile);
        snapshot.Issues = IssueDetector.Detect(snapshot, keywords, config);
        snapshot.Suggestions = LinkSuggester.Suggest(snapshot);
        IssuePrioritizer.Apply(snapshot);
        return snapshot;
    }

    public static void ApplyScores(RunSnapshot snapshot, IReadOnlyDictionary<string, (double PageRank, double IndexablePageRank)> scores,
        IReadOnlyCollection<string> keywords, bool rawPageRankComputed = true, bool weightedPageRankComputed = true)
    {
        foreach (var page in snapshot.Pages)
        {
            if (!scores.TryGetValue(page.Url, out var score))
                continue;

            page.PageRank = score.PageRank;
            page.IndexablePageRank = score.IndexablePageRank;
            if (rawPageRankComputed) page.PageRankSource = "Neo4j";
            if (page.Indexable && weightedPageRankComputed) page.IndexablePageRankSource = "Neo4j";
        }

        IssueDetector.RefreshRankIssues(snapshot, keywords);
    }

    private static SnapshotPage Map(PageSnapshot source, bool indexable, string reason, string target)
    {
        return new SnapshotPage
        {
            VisibilityRenders=source.VisibilityRenders.ToList(),
            Study = source.Study.ToList(),
            RobotsDecision = source.RobotsDecision,
            Navigation = source.Navigation,
            Http = source.Http,
            Document = source.Document,
            Url = source.Url,
            FinalUrl = source.FinalUrl.Length == 0 ? source.Url : source.FinalUrl,
            StatusCode = source.StatusCode,
            Depth = source.Depth,
            InSitemap = source.InSitemap,
            RobotsAllowed = source.RobotsAllowed,
            Indexable = indexable,
            IndexableReason = reason,
            IndexableTarget = target,
            Title = source.Title,
            RawTitle = source.RawTitle,
            TitleDiffers = source.TitleDiffers,
            MetaDescription = source.MetaDescription,
            H1 = source.H1,
            Canonical = source.Canonical,
            RawCanonical = source.RawCanonical,
            CanonicalDiffers = source.CanonicalDiffers,
            MetaRobots = source.MetaRobots,
            RawMetaRobots = source.RawMetaRobots,
            MetaRobotsDiffers = source.MetaRobotsDiffers,
            XRobotsTag = source.XRobotsTag,
            WordCount = source.WordCount,
            RawWordCount = source.RawWordCount,
            LinkExtractionLimitReached = source.LinkExtractionLimitReached,
            RenderedOnlyLinks = source.RenderedOnlyLinks,
            RenderedOnlyLinkSample = source.RenderedOnlyLinkSample,
            JsonLdTypes = string.Join(", ", source.JsonLdTypes),
            Redirects = source.Redirects,
            LayoutDuration = source.LayoutDuration,
            ScriptDuration = source.ScriptDuration,
            TaskDuration = source.TaskDuration,
            JsHeapUsedSize = source.JsHeapUsedSize,
            JsHeapTotalSize = source.JsHeapTotalSize,
            Nodes = source.Nodes,
            JsEventListeners = source.JsEventListeners,
            Error = source.Error,
            SimHash = source.VisibleText.Length == 0 ? "" : SimHash.Compute(TextTokens.Tokenize(source.VisibleText)).ToString("X16")
        };
    }

    private static void CountLinks(IReadOnlyList<SnapshotPage> pages, IReadOnlyList<SnapshotLink> links)
    {
        var byUrl = pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        foreach (var page in pages)
            page.OutboundLinks = links.Count(link => link.From.Equals(page.Url, StringComparison.Ordinal));

        foreach (var group in links.Where(link => !link.External && !link.Nofollow).GroupBy(link => link.To, StringComparer.Ordinal))
        {
            if (byUrl.TryGetValue(group.Key, out var page))
                page.InboundLinks = group.Count();
        }
    }

    private static void AssignClickDepth(IReadOnlyList<SnapshotPage> pages, IReadOnlyList<SnapshotLink> links, string startUrl)
    {
        var byUrl = pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        foreach (var page in pages)
            page.ClickDepth = -1;

        if (!byUrl.ContainsKey(startUrl))
            return;

        // The start address may only be a redirect. Depth zero is the page it lands on, which holds the links.
        var root = Resolve(startUrl, byUrl);
        if (!byUrl.ContainsKey(root))
            root = startUrl;

        var neighbors = links.Where(link => !link.External && !link.Nofollow)
            .GroupBy(link => link.From, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(link => Resolve(link.To, byUrl)).ToList(), StringComparer.Ordinal);

        var queue = new Queue<string>();
        byUrl[root].ClickDepth = 0;
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var depth = byUrl[current].ClickDepth;
            if (!neighbors.TryGetValue(current, out var next))
                continue;

            foreach (var target in next.Distinct(StringComparer.Ordinal))
            {
                if (!byUrl.TryGetValue(target, out var page) || page.ClickDepth >= 0)
                    continue;

                page.ClickDepth = depth + 1;
                queue.Enqueue(target);
            }
        }
    }

    private static string Resolve(string url, Dictionary<string, SnapshotPage> pages)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = url;
        while (pages.TryGetValue(current, out var page) && seen.Add(current))
        {
            if (page.StatusCode is >= 300 and < 400 && page.FinalUrl.Length > 0 && !page.FinalUrl.Equals(current, StringComparison.Ordinal))
            {
                current = page.FinalUrl;
                continue;
            }

            break;
        }

        return current;
    }

    private static void AssignPageRank(IReadOnlyList<SnapshotPage> pages, IReadOnlyList<SnapshotLink> links)
    {
        var urls = pages.Select(page => page.Url).ToList();
        var rawEdges = links.Where(link => !link.External).Select(link => (link.From, link.To, Weight: 1d)).ToList();
        var raw = PageRankMath.Compute(urls, rawEdges);
        var draft = new RunSnapshot { Pages = pages.ToList(), Links = links.ToList() };
        var indexableNodes = pages.Where(page => page.Indexable).Select(page => page.Url).ToList();
        var indexable = PageRankMath.Compute(indexableNodes, RankGraph.IndexableEdges(draft));

        foreach (var page in pages)
        {
            page.PageRank = raw.GetValueOrDefault(page.Url);
            page.IndexablePageRank = indexable.GetValueOrDefault(page.Url);
            page.PageRankSource = "Local";
            if (page.Indexable) page.IndexablePageRankSource = "Local";
        }
    }

    private static List<NearDuplicate> FindDuplicates(IReadOnlyList<PageSnapshot> sources, Dictionary<string, SnapshotPage> pages)
    {
        var fingerprints = sources
            .Where(page => page.StatusCode == 200 && page.WordCount >= 50)
            .Select(page => (page.Url, Hash: SimHash.Compute(TextTokens.Tokenize(page.VisibleText)), page.Title))
            .ToList();

        var duplicates = new List<NearDuplicate>();
        for (var i = 0; i < fingerprints.Count; i++)
        {
            for (var j = i + 1; j < fingerprints.Count; j++)
            {
                var distance = SimHash.Distance(fingerprints[i].Hash, fingerprints[j].Hash);
                if (distance > 3)
                    continue;

                duplicates.Add(new NearDuplicate
                {
                    Url = fingerprints[i].Url,
                    OtherUrl = fingerprints[j].Url,
                    Distance = distance,
                    Title = pages.TryGetValue(fingerprints[i].Url, out var page) ? page.Title : fingerprints[i].Title
                });
            }
        }

        return duplicates;
    }
}
