using System.Globalization;
using System.Numerics;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Evidence;

internal static class PhaseTwoHistory
{
    private sealed record Sample(
        DateTimeOffset Time,
        string Mode,
        string? Raw,
        string? Rendered,
        bool BodyComplete,
        bool AnchorsComplete,
        Dictionary<string, string> Anchors,
        string[] Images,
        string[] Videos,
        string[] Shingles,
        string[] Alternates,
        bool AlternatesComplete,
        string[] Dates,
        Dictionary<string, int> Internal,
        Dictionary<string, int> External
    );

    internal static void Apply(RunSnapshot current, IEnumerable<RunSnapshot> previous, string? runDirectory = null)
    {
        var timelines = new Dictionary<string, List<Sample>>(StringComparer.Ordinal);
        var contentFirst = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var shingleFirst = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var gaps = new Dictionary<string, int>(StringComparer.Ordinal);
        var skipped = 0;
        var snapshots = 0;
        var currentTimes = current.Pages.ToDictionary(
            p => p.Url,
            p => p.Http?.StartedAt ?? current.CrawledAt,
            StringComparer.Ordinal
        );
        static string? Authority(RunSnapshot s) =>
            Uri.TryCreate(s.StartUrl, UriKind.Absolute, out var url)
                ? url.GetLeftPart(UriPartial.Authority)
                : null;
        foreach (var snapshot in previous.Append(current))
        {
            if (
                snapshot.PhaseTwoVersion != current.PhaseTwoVersion
                || snapshot.Host != current.Host
                || Authority(snapshot) != Authority(current)
                || snapshot.CrawledAt > current.CrawledAt
            )
            {
                skipped++;
                continue;
            }
            snapshots++;
            var links = snapshot.Links.ToLookup(x => x.From, StringComparer.Ordinal);
            foreach (var p in snapshot.Pages)
            {
                var directory = ReferenceEquals(snapshot, current) ? runDirectory : snapshot.EvidenceDirectory;
                var attached = false;
                if (p.Document == null && !string.IsNullOrWhiteSpace(directory))
                {
                    var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(directory, p.Url);
                    if (evidence != null)
                    {
                        p.Document = evidence.Document;
                        if (p.Study.Count == 0)
                            p.Study = [.. evidence.Study];
                        attached = true;
                    }
                }
                var doc = p.Document?.Rendered ?? p.Document?.Raw;
                if (p.StatusCode is < 200 or >= 300 || doc == null)
                {
                    gaps[p.Url] = gaps.GetValueOrDefault(p.Url) + 1;
                    if (attached)
                    {
                        p.Document = null;
                        if (!ReferenceEquals(snapshot, current))
                            p.Study = [];
                    }
                    continue;
                }
                var fp = p.Study.FirstOrDefault(r => r.Kind == "fingerprint");
                if (fp == null)
                {
                    if (attached)
                    {
                        p.Document = null;
                        if (!ReferenceEquals(snapshot, current))
                            p.Study = [];
                    }
                    continue;
                }
                var at = p.Http?.StartedAt ?? snapshot.CrawledAt;
                if (
                    !ReferenceEquals(snapshot, current)
                    && currentTimes.TryGetValue(p.Url, out var currentTime)
                    && at >= currentTime
                )
                {
                    if (attached)
                    {
                        p.Document = null;
                        p.Study = [];
                    }
                    continue;
                }
                if (!timelines.TryGetValue(p.Url, out var series))
                    timelines[p.Url] = series = [];
                var sample = new Sample(
                    at,
                    fp.Values.GetValueOrDefault("comparison") ?? "",
                    fp.Values.GetValueOrDefault("raw"),
                    fp.Values.GetValueOrDefault("rendered"),
                    fp.Values.GetValueOrDefault("complete") == "true",
                    p.Http?.TextTruncated != true && !doc.SampleLimitReached,
                    doc.Anchors.GroupBy(a => a.Href)
                        .ToDictionary(
                            g => g.Key,
                            g =>
                                string.Join(
                                    '\n',
                                    g.Select(a => a.Text + "|" + a.Rel)
                                        .Order(StringComparer.Ordinal)
                                )
                        ),
                    doc.ImageOccurrences.Select(i => i.Url).Distinct().ToArray(),
                    doc.Study.Where(r =>
                            r.Kind == "media" && r.Values.GetValueOrDefault("kind") == "video"
                        )
                        .Select(r => r.Subject)
                        .Distinct()
                        .ToArray(),
                    fp.Values.Where(k => k.Key.StartsWith("shingle."))
                        .Select(k => k.Value)
                        .ToArray(),
                    p.Study.Where(r => r.Kind == "alternate" && r.Values.ContainsKey("url"))
                        .Select(r => r.Values["url"] + " " + r.Values.GetValueOrDefault("language"))
                        .Distinct()
                        .ToArray(),
                    !doc.SampleLimitReached && p.Document?.Raw?.SampleLimitReached != true
                        && p.Http?.BodyTruncated != true && p.Http?.TextTruncated != true
                        && !p.Study.Any(a => a.Kind == "alternate" && a.Source == "sitemap"),
                    doc.Dates.Select(d => d.Value).Order(StringComparer.Ordinal).ToArray(),
                    links[p.Url]
                        .Where(l => !l.External)
                        .GroupBy(l => l.To)
                        .ToDictionary(g => g.Key, g => g.Sum(l => l.Count), StringComparer.Ordinal),
                    links[p.Url]
                        .Where(l => l.External)
                        .GroupBy(l => l.To)
                        .ToDictionary(g => g.Key, g => g.Sum(l => l.Count), StringComparer.Ordinal)
                );
                series.Add(sample);
                foreach (var s in sample.Shingles)
                    Earliest(shingleFirst, s, at);
                foreach (
                    var a in doc.Study.Where(r =>
                        r.Kind == "asset" && r.Values.ContainsKey("sha256")
                    )
                )
                    Earliest(contentFirst, a.Values["sha256"], at);
                if (attached)
                {
                    p.Document = null;
                    if (!ReferenceEquals(snapshot, current))
                        p.Study = [];
                }
            }
        }
        var pages = current.Pages.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var firstSeen = new List<DateTimeOffset>();
        var articles = new List<DateTimeOffset?>();
        var bylines = new List<DateTimeOffset>();
        var hostFirst = timelines
            .Values.SelectMany(s => s)
            .Select(s => (DateTimeOffset?)s.Time)
            .Min();
        foreach (var (url, all) in timelines)
        {
            if (
                !pages.TryGetValue(url, out var page)
                || page.StatusCode is < 200 or >= 300
            )
                continue;
            if (page.Document == null && !string.IsNullOrWhiteSpace(runDirectory))
            {
                var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(runDirectory, page.Url);
                if (evidence != null)
                {
                    page.Document = evidence.Document;
                    if (page.Study.Count == 0)
                        page.Study = [.. evidence.Study];
                }
            }
            if (page.Document == null)
                continue;
            var series = all.OrderBy(s => s.Time).DistinctBy(s => s.Time).ToArray();
            var now = series[^1];
            var eligible = series.Where(s => s.Mode == now.Mode).ToArray();
            var first = series[0].Time;
            firstSeen.Add(first);
            var r = EvidenceRecord.At(
                "pageHistory",
                url,
                "up to 8 retained phase 2 snapshots plus current"
            );
            page.Study.Add(r);
            r.Put("url", url);
            r.Put("observedAt", now.Time);
            r.Put("observedAtUsec", (now.Time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10);
            r.Put("firstSeen", first);
            r.Put("hostFirstSeen", hostFirst);
            if (hostFirst.HasValue)
                r.Put("hostAgeDays", (now.Time - hostFirst.Value).TotalDays);
            r.Put("internalLinks", now.Internal.Values.Sum());
            r.Put("externalLinks", now.External.Values.Sum());
            r.Put("bodyHash", now.Rendered ?? now.Raw);
            if (now.Rendered != null)
                r.Put(
                    "renderObservedAtUsec",
                    page.Study.FirstOrDefault(o =>
                            o.Kind == "browser" && o.Values.ContainsKey("renderObservedAtUsec")
                        )
                        ?.Values.GetValueOrDefault("renderObservedAtUsec")
                );
            r.Put("observedFetchGaps", gaps.GetValueOrDefault(url));
            r.Put("comparableSamples", eligible.Length);
            if (page.Http?.ResponseHeaders.TryGetValue("Last-Modified", out var mod) == true)
                r.Put("lastModified", mod.FirstOrDefault());
            var distances = new List<int>();
            var changeEnds = new List<DateTimeOffset>();
            for (int i = 1; i < eligible.Length; i++)
            {
                var a = eligible[i - 1];
                var b = eligible[i];
                if (!a.BodyComplete || !b.BodyComplete)
                    continue;
                var seconds = (b.Time - a.Time).TotalSeconds;
                var raw = Distance(a.Raw, b.Raw);
                var rendered = Distance(a.Rendered, b.Rendered);
                var distance = rendered ?? raw;
                if (distance.HasValue)
                {
                    distances.Add(distance.Value);
                    if (distance >= 4)
                    {
                        changeEnds.Add(b.Time);
                        r.Put("changedAfter", a.Time);
                        r.Put("changedBy", b.Time);
                        r.Put("changeSource", "body SimHash Hamming distance >= 4");
                    }
                }
                if (i == eligible.Length - 1)
                {
                    r.Put("intervalSeconds", seconds);
                    r.Put("rawDistance", raw);
                    r.Put("distance", rendered);
                    r.Put("lastBodyDistance", distance);
                    if (a.AnchorsComplete && b.AnchorsComplete)
                    {
                        r.Put("internalDelta", EdgeDifference(a.Internal, b.Internal));
                        r.Put("externalDelta", EdgeDifference(a.External, b.External));
                    }
                    if (a.Dates.Length > 0 || b.Dates.Length > 0)
                    {
                        var d = EvidenceRecord.At("pageType", url, "declared time samples");
                        d.Put("dateChanges", !a.Dates.SequenceEqual(b.Dates));
                        page.Study.Add(d);
                    }
                }
            }
            if (distances.Count > 0)
            {
                r.Put("intervals", distances.Count);
                r.Put("meanDistance", distances.Average());
                if (changeEnds.Count >= 2)
                    r.Put(
                        "meanChangeIntervalSeconds",
                        (changeEnds[^1] - changeEnds[0]).TotalSeconds / (changeEnds.Count - 1)
                    );
            }
            foreach (
                var href in eligible
                    .SelectMany(s => s.Anchors.Keys)
                    .Distinct()
                    .Order(StringComparer.Ordinal)
                    .Take(256)
            )
            {
                var observed = eligible.Where(s => s.Anchors.ContainsKey(href)).ToArray();
                var h = EvidenceRecord.At(
                    "anchorHistory",
                    href,
                    "same URL, representation and viewport"
                );
                h.Put("firstSeen", observed[0].Time);
                h.Put("lastSeen", observed[^1].Time);
                for (int i = 1; i < eligible.Length; i++)
                {
                    var a = eligible[i - 1];
                    var b = eligible[i];
                    var was = a.Anchors.TryGetValue(href, out var prior);
                    var isPresent = b.Anchors.TryGetValue(href, out var value);
                    if (isPresent && !was && a.AnchorsComplete)
                    {
                        h.Put("addedAfter", a.Time);
                        h.Put("addedBy", b.Time);
                        h.Put("lastChanged", b.Time);
                    }
                    if (was && !isPresent && b.AnchorsComplete)
                    {
                        h.Put("removedBy", b.Time);
                        h.Put("lastChanged", b.Time);
                    }
                    if (was && isPresent && prior != value)
                        h.Put("lastChanged", b.Time);
                }
                if (now.Anchors.ContainsKey(href) || now.AnchorsComplete)
                    h.Put("removed", !now.Anchors.ContainsKey(href));
                page.Study.Add(h);
            }
            var doc = page.Document.Rendered ?? page.Document.Raw!;
            foreach (var img in now.Images)
            {
                var h = EvidenceRecord.At("imageHistory", img, "image occurrence on page");
                var seen = eligible.Where(s => s.Images.Contains(img)).ToArray();
                h.Put("firstSeen", seen[0].Time);
                h.Put("firstSeenSec", seen[0].Time.ToUnixTimeSeconds());
                h.Put("lastSeen", seen[^1].Time);
                var sha = doc
                    .Study.FirstOrDefault(v => v.Kind == "asset" && v.Subject == img)
                    ?.Values.GetValueOrDefault("sha256");
                if (sha != null && contentFirst.TryGetValue(sha, out var when))
                    h.Put("contentFirstSeen", when);
                page.Study.Add(h);
            }
            foreach (var v in now.Videos)
            {
                var h = EvidenceRecord.At("mediaHistory", v, "media occurrence on page");
                h.Put(
                    "firstSeenSec",
                    eligible.First(s => s.Videos.Contains(v)).Time.ToUnixTimeSeconds()
                );
                page.Study.Add(h);
            }
            // A response timestamp cannot date a link change. Bound changes between
            // complete comparable captures. Sitemap coverage is independent of the page.
            if (now.Mode.Length > 0 && now.AlternatesComplete && now.BodyComplete
                && now.Time == currentTimes[url])
            {
                var complete = eligible.Where(s => s.AlternatesComplete && s.BodyComplete
                    && s.Time != default).ToArray();
                for (var i = complete.Length - 1; i > 0; i--)
                {
                    if (complete[i].Alternates.ToHashSet(StringComparer.Ordinal)
                        .SetEquals(complete[i - 1].Alternates))
                        continue;
                    foreach (var link in page.Study.Where(a => a.Kind == "alternate"))
                    {
                        link.Put("lastModifiedAfterMs", complete[i - 1].Time.ToUnixTimeMilliseconds());
                        link.Put("lastModifiedMs", complete[i].Time.ToUnixTimeMilliseconds());
                    }
                    break;
                }
            }
            foreach (var key in now.Alternates)
            {
                var h = EvidenceRecord.At("alternateHistory", key, "declared hreflang");
                h.Put(
                    "firstSeenMs",
                    eligible.First(s => s.Alternates.Contains(key)).Time.ToUnixTimeMilliseconds()
                );
                if (
                    page.Study.Any(a =>
                        a.Kind == "alternate"
                        && a.Values.GetValueOrDefault("url")
                            + " "
                            + a.Values.GetValueOrDefault("language")
                            == key
                        && int.TryParse(a.Values.GetValueOrDefault("targetStatus"), out var status)
                        && status is >= 200 and < 300
                    )
                )
                    h.Put("lastVerifiedMs", now.Time.ToUnixTimeMilliseconds());
                page.Study.Add(h);
            }
            foreach (var shingle in now.Shingles)
            {
                var h = EvidenceRecord.At("shingleHistory", shingle, "sampled token trigram");
                h.Put("firstSeen", shingleFirst[shingle]);
                page.Study.Add(h);
            }
            var dates = page
                .Study.Where(d => d.Kind == "date" && d.Values.ContainsKey("bylineInstant"))
                .Select(d =>
                    DateTimeOffset.FromUnixTimeSeconds(
                        long.Parse(d.Values["bylineInstant"], CultureInfo.InvariantCulture)
                    )
                )
                .ToArray();
            bylines.AddRange(dates);
            if (
                doc.Study.Any(d =>
                    d.Kind.StartsWith("schema.") && PublisherAnalysis.Article(d.Kind[7..])
                )
            )
                articles.Add(dates.Length > 0 ? dates.Max() : null);
            if (!string.IsNullOrWhiteSpace(runDirectory))
            {
                PageSpillStore.Write(runDirectory, page);
                page.Document = null;
                page.Study = [];
            }
        }
        var site = EvidenceRecord.At(
            "siteHistory",
            current.Host,
            "successful current pages and retained history"
        );
        site.Put("observedAtSec", current.CrawledAt.ToUnixTimeSeconds());
        site.Put("urlCount", firstSeen.Count);
        site.Put("articleCount", articles.Count);
        site.Put("inspectedRuns", snapshots);
        site.Put("excludedRuns", skipped);
        if (bylines.Count > 0)
            site.Put("latestBylineSec", bylines.Max().ToUnixTimeSeconds());
        if (firstSeen.Count > 0)
            site.Put("latestFirstSeenSec", firstSeen.Max().ToUnixTimeSeconds());
        current.Study.Add(site);
        Buckets(firstSeen, "urlBucketCount");
        Buckets(articles.OfType<DateTimeOffset>(), "articleBucketCount");
        void Buckets(IEnumerable<DateTimeOffset> dates, string metric)
        {
            foreach (var g in dates.GroupBy(d => d.ToUnixTimeSeconds() / 2592000))
            {
                var b = EvidenceRecord.At(
                    "siteHistory",
                    DateTimeOffset.FromUnixTimeSeconds(g.Key * 2592000).ToString("O"),
                    "30-day UTC epoch bucket"
                );
                b.Put(metric, g.Count());
                current.Study.Add(b);
            }
        }
    }

    private static long EdgeDifference(
        Dictionary<string, int> oldEdges,
        Dictionary<string, int> newEdges
    ) =>
        oldEdges
            .Keys.Union(newEdges.Keys, StringComparer.Ordinal)
            .Sum(k =>
                Math.Abs((long)oldEdges.GetValueOrDefault(k) - newEdges.GetValueOrDefault(k))
            );

    private static int? Distance(string? a, string? b) =>
        ulong.TryParse(a, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var x)
        && ulong.TryParse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var y)
            ? BitOperations.PopCount(x ^ y)
            : null;

    private static void Earliest(
        Dictionary<string, DateTimeOffset> values,
        string k,
        DateTimeOffset d
    )
    {
        if (!values.TryGetValue(k, out var old) || d < old)
            values[k] = d;
    }
}
