using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal static class CrossPageEvidence
{
    internal static void Apply(RunSnapshot run, UrlNormalizer urls, Func<string, PageSnapshot> resolve)
    {
        var inbound = run.Links.ToLookup(l => l.To, StringComparer.Ordinal);
        var documents = run.Pages.Where(p => SiteDiagnostics.Effective(resolve(p.Url).Document) != null).ToArray();
        var images = documents.SelectMany(p => SiteDiagnostics.Effective(resolve(p.Url).Document)!.ImageOccurrences
            .Select(i => (Target:urls.Normalize(i.Url), Source:p.Url))).ToLookup(x => x.Target, x => x.Source);
        run.ImageReferences = images.Where(g => g.Key != null).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => { var sources = g.Distinct().Order(StringComparer.Ordinal).ToArray(); return new ImageReference(g.Key!, sources.Length, sources.Take(32).ToArray()); }).ToList();
        var paired = run.Pages.Select(p => p.Navigation).OfType<DeviceNavigation>()
            .Where(n => n.Mobile != null && n.Desktop != null && n.Mobile != n.Desktop)
            .ToLookup(n => n.Mobile, n => n.Desktop);
        var keywords = run.KeywordHits.ToLookup(k => k.Url);
        var edges = RankGraph.IndexableEdges(run).ToLookup(e => e.From);
        var outgoing = run.Links.ToLookup(l => l.From);
        var templates = documents.GroupBy(p => urls.Template(p.Url)).ToArray();
        foreach (var page in run.Pages)
        {
            var result = page.Diagnostics!;
            var ranked = edges[page.Url].ToArray();
            var totalWeight = ranked.Sum(e => e.Weight);
            result.IndexableEdges = ranked.OrderByDescending(e => e.Weight).ThenBy(e => e.To, StringComparer.Ordinal).Take(32)
                .Select(e => new RankEdgeShare(e.To, e.Weight, totalWeight, e.Weight / totalWeight)).ToList();
            var hosts = outgoing[page.Url].Select(e => new Uri(e.To).IdnHost).Distinct().Order(StringComparer.Ordinal).ToArray();
            var loaded = resolve(page.Url);
            page.Document = loaded.Document;
            page.Http ??= loaded.Http;
            if (page.Document != null)
            {
                result.OutgoingHosts = hosts.Take(32).ToList();
                result.Measures["distinctOutgoingHosts"] = hosts.Length;
            }
            var refs = inbound[page.Url].ToList();
            var uri = new Uri(page.Url);
            result.Referrers = refs.Select(r => r.From).Distinct().Order(StringComparer.Ordinal).Take(32).ToList();
            result.ImageReferrers = images[page.Url].Distinct().Order(StringComparer.Ordinal).Take(32).ToList();
            result.Measures["sameHostIncomingOccurrences"] = refs.Where(r => new Uri(r.From).IdnHost == uri.IdnHost).Sum(r => r.Count);
            if (result.RegistrableDomain != null)
                result.Measures["sameDomainIncomingOccurrences"] = refs.Where(r => DomainNames.Registrable(new Uri(r.From).IdnHost) == result.RegistrableDomain).Sum(r => r.Count);
            if (page.Navigation is { Desktop: not null, Mobile: not null } nav)
                result.Measures["distinctDesktopUrlsAtMobileDestination"] = paired[nav.Mobile].Distinct().Count();
            result.Measures["distinctIncomingDomains"] = refs.Select(l => DomainNames.Registrable(new Uri(l.From).IdnHost)).OfType<string>().Distinct().Count();
            if (page.Document == null)
            {
                page.Document = null;
                continue;
            }
            if (page.WordCount > 0)
                result.Repetitions = keywords[page.Url].Where(k => k.BodyCount > 0).OrderByDescending(k => k.BodyCount).ThenBy(k => k.Keyword, StringComparer.Ordinal)
                    .Take(32).Select(k => new Repetition(k.Keyword, result.Template!, k.BodyCount, page.WordCount, (double)k.BodyCount / page.WordCount)).ToList();
            var doc = SiteDiagnostics.Effective(page.Document)!;
            result.Measures["sampleNamedSectionTargets"] = doc.NamedAnchors.Distinct().Count();
            if (doc.Sections.Count != 0) result.Measures["allSampleSectionsNamed"] = doc.Sections.All(s => s.Id.Length > 0) ? 1 : 0;
            var dates = doc.Dates.Concat(doc.Metadata.Where(m => m.Name is "article:published_time" or "article:modified_time")).ToList();
            if (page.Http?.ResponseHeaders.TryGetValue("Last-Modified", out var modified) == true)
                dates.AddRange(modified.Select(value => new NamedValue("HTTP Last-Modified", value)));
            var observedDays = dates.Select(d => DateTimeOffset.TryParse(d.Value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date.ToString("yyyy-MM-dd") : null).OfType<string>().Distinct().Count();
            if (observedDays > 0) result.Measures["distinctDeclaredCalendarDays"] = observedDays;
            if (doc.DescriptionCaptureTruncated == true) result.Findings.Add("description exceeds 1024-character evidence sample");
            foreach (var group in doc.ImageOccurrences.GroupBy(i => i.Url))
            {
                if (string.IsNullOrWhiteSpace(group.Key)) continue;
                foreach (var directive in result.Directives.Where(d => d.Name is "noimageindex" || d.Agent == "googlebot-image"))
                    result.ImageDirectives.Add(directive with { SubjectUrl = group.Key });
            }
            if (string.IsNullOrWhiteSpace(page.Title)) result.Findings.Add("empty title");
            else if (result.Measures.GetValueOrDefault("pagesWithSameTitle") > 1) result.Findings.Add("repeated title");
            if (page.TitleDiffers) result.Findings.Add("raw and rendered titles differ");
            if (string.IsNullOrWhiteSpace(page.MetaDescription)) result.Findings.Add("empty description");
            else if (result.Measures.GetValueOrDefault("pagesWithSameDescription") > 1) result.Findings.Add("repeated description");
            foreach (var reply in page.Document.BrowserResponses)
            {
                if (reply.Kind == "Image" && reply.Robots is { Length: > 0 })
                {
                    var observed = new SnapshotPage { Http = new HttpObservation { ResponseHeaders = new() { ["X-Robots-Tag"] = [reply.Robots] } } };
                    result.ImageDirectives.AddRange(DirectiveEvidence.Read(observed).Select(d => d with { Source = "image HTTP X-Robots-Tag", SubjectUrl = reply.Url }));
                }
                if (reply.Kind is "Image" or "Media" || reply.Kind == "Document" && reply.IsMainFrame == false)
                {
                    var framing = reply.Kind == "Document" && Uri.TryCreate(reply.ParentOrigin, UriKind.Absolute, out var parent)
                        ? FramePolicy(parent, reply) : null;
                    result.ResourcePolicies.Add(new(page.Url, reply.Url, reply.Kind, reply.Robots, framing, reply.ParentOrigin, reply.FrameCommitted));
                }
            }

            page.Document = null;
        }
        foreach (var template in templates)
        {
            // Bound comparisons per template. Each example includes the inspected distance.
            var candidates = template.Where(p => !string.IsNullOrWhiteSpace(p.MetaDescription)).OrderBy(p => p.Url, StringComparer.Ordinal)
                .Select(p => (Page:p, Hash:SimHash.Compute(TextTokens.Tokenize(p.MetaDescription)))).ToArray();
            var exact = candidates.CountBy(p => string.Join(' ', TextTokens.Tokenize(p.Page.MetaDescription))).ToDictionary();
            foreach (var item in candidates)
            {
                var report = item.Page.Diagnostics!;
                report.Measures["templateSameDescriptions"] = exact[string.Join(' ', TextTokens.Tokenize(item.Page.MetaDescription))];
                report.Measures["templateDescriptionCandidates"] = candidates.Length;
                var sample = candidates.Where(p => p.Page != item.Page).Take(64);
                var n = 0;
                foreach (var candidate in sample)
                {
                    n++;
                    var distance = SimHash.Distance(item.Hash, candidate.Hash);
                    if (distance <= 3 && report.Examples.Count < 16)
                        report.Examples.Add(new("meta description SimHash distance " + distance, candidate.Page.Url));
                }
                report.Measures["templateDescriptionComparisons"] = n;
            }
        }
    }

    // Direct-parent prediction. Complex policies and ancestor chains need browser-level enforcement evidence.
    internal static string? FramePolicy(Uri parent, BrowserTransaction target)
    {
        if (!Uri.TryCreate(target.Url, UriKind.Absolute, out var child)) return null;
        var sameOrigin = child.GetLeftPart(UriPartial.Authority) == parent.GetLeftPart(UriPartial.Authority);
        var sources = target.FrameAncestors?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
        if (sources is { Length: > 0 })
        {
            if (sources.SequenceEqual(["'none'"])) return "deny";
            if (sources.Contains("*") || sources.Contains("'self'") && sameOrigin ||
                sources.Contains(parent.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase)) return "allow direct parent";
            return sources.All(s => s == "'self'") ? "deny" : "unresolved policy";
        }
        return target.FrameOptions?.Trim().ToUpperInvariant() switch
        {
            "DENY" => "deny",
            "SAMEORIGIN" => sameOrigin ? "allow direct parent" : "deny",
            null => null,
            _ => "unresolved policy"
        };
    }
}
