using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal static class SiteDiagnostics
{
    internal static void Apply(RunSnapshot snapshot, IReadOnlyList<PageSnapshot> sources, IReadOnlyDictionary<string, SnapshotPage> pages, UrlNormalizer normalizer, Func<string, PageSnapshot> resolve, string? runDirectory = null)
    {
        var incoming = snapshot.Links.ToLookup(link => link.To, StringComparer.Ordinal);
        var outgoing = snapshot.Links.ToLookup(link => link.From, StringComparer.Ordinal);
        var sourcePages = sources.ToDictionary(p => p.Url, StringComparer.Ordinal);
        var documented = new List<PageSnapshot>();
        var crumbPairs = new List<(string Url, string Target)>();
        var videoPages = 0;
        var occurrenceRows = new List<(string Source, AnchorSample Anchor)>();
        foreach (var source in sources)
        {
            var loaded = resolve(source.Url);
            if (loaded.Document == null)
                continue;

            documented.Add(source);
            var effective = Effective(loaded.Document);
            if (effective == null)
                continue;
            foreach (var target in effective.BreadcrumbTargets.Select(t => normalizer.Normalize(t) ?? t).Distinct(StringComparer.Ordinal))
                crumbPairs.Add((source.Url, target));
            if (source.JsonLdTypes.Contains("VideoObject", StringComparer.OrdinalIgnoreCase) || effective.Embedded.Any(e => e.Name == "video"))
                videoPages++;
            foreach (var anchor in effective.Anchors)
                occurrenceRows.Add((source.Url, anchor));
        }

        var crumbs = crumbPairs.ToLookup(pair => pair.Target, pair => pair.Url, StringComparer.Ordinal);
        var descriptions = documented.GroupBy(p => NormalizeText(p.MetaDescription)).ToDictionary(g => g.Key, g => g.Count());
        var titles = documented.GroupBy(p => NormalizeText(p.Title)).ToDictionary(g => g.Key, g => g.Count());
        var documentedUrls = documented.Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
        var canonicalGroups = snapshot.Pages.Where(p => documentedUrls.Contains(p.Url)).ToLookup(p => p.IndexableTarget, StringComparer.Ordinal);
        var homeByAuthority = snapshot.Pages.Select(p => new Uri(p.Url).GetLeftPart(UriPartial.Authority)).Distinct()
            .ToDictionary(a => a, a => pages.GetValueOrDefault(a + "/")?.FinalUrl ?? a + "/");
        var observedHomes = homeByAuthority.Values.Distinct().Where(url => documentedUrls.Contains(url)).ToArray();
        var domainHomes = observedHomes.ToLookup(url => DomainNames.Registrable(new Uri(url).IdnHost));
        var videoShare = documented.Count == 0 ? (double?)null : (double)videoPages / documented.Count;
        var templateStats = documented.GroupBy(p => normalizer.Template(p.Url))
            .ToDictionary(g => g.Key, g => new DescriptionGroup(g.Select(p => NormalizeText(p.MetaDescription))));
        var duplicateInbound = canonicalGroups.ToDictionary(g => g.Key, g =>
        {
            var links = g.SelectMany(member => incoming[member.Url]).ToList();
            return (Occurrences: links.Sum(l => l.Count), Redundant: links.Sum(l => l.Count - 1));
        });
        var redirectsTo = snapshot.Pages.Where(p => p.StatusCode is >= 300 and < 400 && p.Url != p.FinalUrl)
            .ToLookup(p => p.FinalUrl, StringComparer.Ordinal);
        foreach (var page in snapshot.Pages)
        {
            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var uri)) continue;
            var loaded = resolve(page.Url);
            page.Document = loaded.Document;
            page.Http ??= loaded.Http;
            var homeUrl = homeByAuthority[uri.GetLeftPart(UriPartial.Authority)];
            var report = new PageDiagnostics
            {
                Host = uri.IdnHost,
                RegistrableDomain = DomainNames.Registrable(uri.IdnHost),
                CountryTldHint = CountryTld(uri.IdnHost),
                LocalePathHint = uri.Segments.Select(s => s.Trim('/')).FirstOrDefault(s => Regex.IsMatch(s, "^[a-z]{2}-[A-Za-z]{2}$")),
                Representation = page.Document?.Rendered != null ? "rendered" : page.Document?.Raw != null ? "raw" : null,
                Directives = DirectiveEvidence.Read(page)
            };
            page.Diagnostics = report;
            report.Template = normalizer.Template(page.Url);
            var numbers = report.Measures;
            numbers["observedIncomingOccurrences"] = incoming[page.Url].Sum(l => l.Count);
            numbers["observedIncomingSourceHosts"] = incoming[page.Url].Select(l => new Uri(l.From).IdnHost).Distinct().Count();
            numbers["observedBreadcrumbSourcePages"] = crumbs[page.Url].Count();
            numbers["redirectSourcesToDestination"] = redirectsTo[page.FinalUrl].Count();
            numbers["homepageCandidate"] = page.Url == homeUrl ? 1 : 0;
            if (page.Document == null)
            {
                page.Document = null;
                continue;
            }
            var doc = Effective(page.Document)!;
            var edges = outgoing[page.Url].ToList();
            var anchors = doc.Anchors;
            numbers["distinctOutgoingTargets"] = edges.Count;
            numbers["outgoingOccurrences"] = edges.Sum(e => e.Count);
            numbers["externalTargetHosts"] = edges.Where(e => e.External).Select(e => new Uri(e.To).IdnHost).Distinct().Count();
            numbers["linkedExternalOccurrences"] = edges.Where(e => e.External).Sum(e => e.Count);
            numbers["extraLinksToExternalDomains"] = edges.Where(e => e.External).GroupBy(e => DomainNames.Registrable(new Uri(e.To).IdnHost) ?? new Uri(e.To).IdnHost)
                .Sum(g => Math.Max(0, g.Sum(e => e.Count) - 1));
            if (documentedUrls.Contains(homeUrl)) numbers["homeInternalOutdegree"] = outgoing[homeUrl].Count(e => !e.External);
            if (report.RegistrableDomain is { } domainName && domainHomes[domainName].Any())
                numbers["minDomainHomeOutdegree"] = domainHomes[domainName].Min(u => outgoing[u].Count(e => !e.External));
            numbers["documentAliasesIncludingSelf"] = doc.Alternates.Select(a => a.Value).Append(page.Url).Distinct().Count();
            if (duplicateInbound.TryGetValue(page.IndexableTarget, out var group))
            {
                numbers["canonicalGroupIncomingOccurrences"] = group.Occurrences;
                numbers["canonicalGroupRepeatedOccurrences"] = group.Redundant;
            }
            var bothRepresentations = (page.Document.Raw?.Anchors ?? []).Concat(page.Document.Rendered?.Anchors ?? []);
            foreach (var anchor in bothRepresentations)
            {
                if (!Uri.TryCreate(anchor.Href, UriKind.Absolute, out var dest)) continue;
                anchor.SameHost = string.Equals(dest.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase);
                var domain = DomainNames.Registrable(dest.IdnHost);
                if (domain != null && report.RegistrableDomain != null) anchor.SameDomain = domain == report.RegistrableDomain;
            }
            var title = NormalizeText(page.Title);
            var description = NormalizeText(page.MetaDescription);
            numbers["pagesWithSameTitle"] = titles[title];
            numbers["pagesWithSameDescription"] = descriptions[description];
            if (documentedUrls.Contains(homeUrl) && pages.GetValueOrDefault(homeUrl) is { } homepage)
                numbers["duplicateHomepageDescription"] = page.Url != homeUrl && description.Length > 0 && description == NormalizeText(homepage.MetaDescription) ? 1 : 0;
            var template = templateStats[normalizer.Template(page.Url)];
            if (description.Length > 0)
            {
                numbers["templatePagesWithSameLeadingSixWords"] = template.Prefix.GetValueOrDefault(Edge(description, true));
                numbers["templatePagesWithSameTrailingSixWords"] = template.Suffix.GetValueOrDefault(Edge(description, false));
            }
            if (videoShare.HasValue) numbers["siteObservedVideoPageFraction"] = videoShare.Value;
            foreach (var alt in doc.Alternates)
            {
                var target = normalizer.Normalize(alt.Value);
                if (target == null) continue;
                var state = "unobserved";
                if (pages.TryGetValue(target, out _))
                {
                    var otherDoc = Effective(resolve(target).Document);
                    if (otherDoc != null)
                        state = otherDoc.Alternates.Any(a => normalizer.Normalize(a.Value) == page.Url) ? "reciprocal" : "return link not observed";
                }
                var region = alt.Name.Split('-').Skip(1).FirstOrDefault(p => p.Length == 2 || p.Length == 3 && p.All(char.IsDigit));
                report.Alternates.Add(new(alt.Name, region, target, state));
            }
            foreach (var sample in anchors)
            {
                var target = normalizer.Normalize(sample.Href);
                if (target != null) AddFragment(report, sample.Href, documentedUrls.Contains(target) ? sourcePages.GetValueOrDefault(target)?.VisibleText : null);
            }

            if (!string.IsNullOrWhiteSpace(runDirectory) && loaded.Document != null)
                PageSpillStore.Write(runDirectory, loaded);

            page.Document = null;
        }
        var occurrenceIndex = occurrenceRows.ToLookup(x => normalizer.Normalize(x.Anchor.Href) ?? "", StringComparer.Ordinal);
        foreach (var page in snapshot.Pages.Where(p => p.Diagnostics != null))
        {
            var anchors = occurrenceIndex[page.Url];
            page.Diagnostics!.Measures["sampleDistinctIncomingPhrases"] = anchors.Select(x => NormalizeText(x.Anchor.Text)).Where(t => t.Length > 0).Distinct().Count();
            var domainPhrases = anchors.Select(x => (Host:new Uri(x.Source).IdnHost, Phrase:NormalizeText(x.Anchor.Text)))
                .Where(x => x.Phrase.Length > 0).Select(x => (x.Host, Domain:DomainNames.Registrable(x.Host), x.Phrase)).ToArray();
            page.Diagnostics.Measures["sampleDomainPhrasePairs"] = domainPhrases.Where(x => x.Domain != null).Select(x => (x.Domain, x.Phrase)).Distinct().Count();
            page.Diagnostics.IncomingPhrases = domainPhrases.GroupBy(x => x.Phrase).OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal).Take(32)
                .Select(g => new IncomingPhrase(g.Key, g.Count(x => x.Host == page.Diagnostics.Host),
                    g.Count(x => x.Domain != null && x.Domain == page.Diagnostics.RegistrableDomain))).ToList();
        }
    }

    internal static DocumentEvidence? Effective(DocumentCapture? doc) => doc?.Rendered ?? doc?.Raw;
    private static string NormalizeText(string? text) => string.Join(' ', TextTokens.Tokenize(text));
    private static string Edge(string text, bool start)
    {
        var words = text.Split(' ');
        return string.Join(' ', start ? words.Take(6) : words.TakeLast(6));
    }
    private sealed class DescriptionGroup(IEnumerable<string> texts)
    {
        internal Dictionary<string,int> Prefix { get; } = texts.CountBy(t => Edge(t, true)).ToDictionary();
        internal Dictionary<string,int> Suffix { get; } = texts.CountBy(t => Edge(t, false)).ToDictionary();
    }
    private static string? CountryTld(string host)
    {
        var tld = host.Split('.')[^1];
        return tld.Length == 2 && tld.All(char.IsAsciiLetter) ? tld.ToUpperInvariant() : null;
    }

    private static void AddFragment(PageDiagnostics report, string href, string? targetText)
    {
        var marker = href.IndexOf(":~:text=", StringComparison.Ordinal);
        if (marker < 0) return;
        var parts = href[(marker + 8)..].Split('&')[0].Split(',').Select(Uri.UnescapeDataString).ToList();
        var prefix = parts.Count > 1 && parts[0].EndsWith('-') ? parts[0][..^1] : "";
        if (prefix.Length > 0) parts.RemoveAt(0);
        var suffix = parts.Count > 1 && parts[^1].StartsWith('-') ? parts[^1][1..] : "";
        if (suffix.Length > 0) parts.RemoveAt(parts.Count - 1);
        if (parts.Count is < 1 or > 2 || parts[0].Length == 0) return;
        var start = parts[0];
        var end = parts.Count == 2 ? parts[1] : "";
        int? matches = null, plain = null, left = null, right = null;
        if (targetText != null)
        {
            matches = plain = left = right = 0;
            var pos = 0;
            while ((pos = targetText.IndexOf(start, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var next = pos + start.Length;
                var endPos = end.Length == 0 ? next : targetText.IndexOf(end, next, StringComparison.OrdinalIgnoreCase);
                if (endPos >= 0)
                {
                    plain++;
                    var hasPrefix = targetText.AsSpan(0, pos).TrimEnd().EndsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    var hasSuffix = targetText.AsSpan(endPos + end.Length).TrimStart().StartsWith(suffix, StringComparison.OrdinalIgnoreCase);
                    if (hasPrefix) left++;
                    if (hasSuffix) right++;
                    if (hasPrefix && hasSuffix) matches++;
                }
                pos = next;
            }
        }
        report.Fragments.Add(new(href, start, end, prefix, suffix, matches, plain, left, right));
    }
}
