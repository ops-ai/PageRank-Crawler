using OfficeOpenXml;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal static class DemandSheets
{
    internal static void Write(ExcelPackage package, RunSnapshot run, SearchInputs inputs, int limit)
    {
        if (inputs.Demand.Length == 0) return;
        var graph = new DemandCommunities(run, inputs);
        var history = new Dictionary<DemandScope, DemandSample>();
        var analyses = new List<DemandAnalysis>();
        foreach (var sample in inputs.Demand)
        {
            analyses.Add(new(sample, history.GetValueOrDefault(sample.Scope), graph, inputs));
            history[sample.Scope] = sample;
        }
        var rows = from analysis in analyses
                   let sample = analysis.Sample
                   let scope = sample.Scope
                   from term in analysis.Terms
                   let cluster = graph.Editorial.GetValueOrDefault(term.TestedUrl)
                   select new { analysis, sample, scope, term, cluster };

        ExcelReport.Add(package, "Demand Scope", analyses.Select(a => new
        {
            a.Sample.Scope.Source, a.Sample.Scope.Market, a.Sample.Scope.Language, a.Sample.Scope.Device, a.Sample.Scope.SiteDomain,
            Captured = Date(a.Sample), Previous = Date(a.Previous), KeywordRows = a.Sample.Terms.Length,
            RankingRows = a.Sample.Rankings.Length, a.Sample.RankingFile,
            SearchSource = a.Sample.Search?.Gsc?.Source ?? "No matching GSC scope", Start = a.Sample.Search?.Gsc?.StartDate,
            End = a.Sample.Search?.Gsc?.EndDate, Crawl = run.StartUrl, CrawlTime = run.CrawledAt.ToString("O"),
            Scope = graph.Preview ? "Preview only · noindex" : "Eligible indexable HTML only",
            KeywordFeaturesSkipped = graph.Keywords.SkippedFeatures, ContentFeaturesSkipped = graph.Content.SkippedFeatures,
            QueryFeaturesSkipped = a.Queries.SkippedFeatures,
            VolumeScope = "Counted once per explicit alias group or case/space variant within this capture. " +
                "Other terms can share demand. Do not sum these rows as a market total.",
            Notes = "Only explicit lost rows show a loss. Blanks are unknown. Compare the same scope and date across tabs. " +
                "A lower position is better. Local link, title and query overlaps suggest checks, not causes or search-engine scores."
        }), limit: limit);
        ExcelReport.Add(package, "Demand Communities",
            from a in analyses
            let scope = a.Sample.Scope
            from p in graph.Pages
            let link = graph.Editorial[p.Url]
            select new
            {
                p.Url, Editorial = link.Id, Structural = graph.Structural[p.Url].Id,
                KeywordGroup = graph.Keywords.Membership.GetValueOrDefault(p.Url),
                ContentGroup = graph.Content.Membership.GetValueOrDefault(p.Url),
                SearchQueryGroup = a.Queries.Membership.GetValueOrDefault(p.Url),
                scope.Source, scope.Market, scope.Language, scope.Device, scope.SiteDomain, Captured = Date(a.Sample),
                p.Indexable, p.IndexableReason, p.Title, p.H1,
                Keywords = Join(graph.Keywords.Features[p.Url]), Queries = Join(a.Queries.Features[p.Url]),
                LinkEvidence = "See Topic Authority and Link Detail. Blank similarity groups have no qualifying edge."
            }, limit: limit);

        ExcelReport.Add(package, "Pillar Page Gaps", rows.Select(x => new
        {
            x.term.Term.Query, x.term.Preferred, x.term.PillarAction, x.term.Term.Intent, x.term.Term.Cluster,
            x.term.CountedVolume, x.term.Term.Canonical, ReportedVolume = x.term.Term.Volume, x.term.VolumeEvidence,
            x.term.Term.VolumeSource, x.term.TestedUrl, EditorialCluster = x.cluster?.Id,
            LinkRepresentative = x.cluster?.Representative, ClusterPages = x.cluster?.Members.Count,
            MatchingMembers = x.cluster == null ? (int?)null :
                x.term.Matches.Count(url => graph.Editorial[url] == x.cluster),
            AllMatchingUrls = Join(x.term.Matches), EditorialPlan = x.term.Term.Action, x.term.Term.Reference,
            x.scope.Source, x.scope.Market, x.scope.Language, x.scope.Device, x.scope.SiteDomain,
            Captured = Date(x.sample), PreviewOnly = graph.Preview
        }), limit: limit);
        ExcelReport.Add(package, "Keyword Competition",
            from x in rows
            from comparison in x.term.Comparisons
            select new
            {
                x.term.Term.Query, x.term.Preferred, x.term.Alignment, Leaders = Join(x.term.Leaders),
                comparison.Finding, comparison.Action, comparison.ComparedWith, comparison.Url, comparison.Evidence,
                x.term.TestedUrl, comparison.ContentOverlap, comparison.QueryOverlap,
                PropertyImpressions = x.term.Property?.Impressions, PropertyClicks = x.term.Property?.Clicks,
                PropertyPosition = x.term.Property?.Position > 0 ? x.term.Property.Position : (double?)null,
                x.term.Term.Intent, EditorialPlan = x.term.Term.Action, x.term.Term.Reference, x.scope.Source, x.scope.Market,
                x.scope.Language, x.scope.Device, x.scope.SiteDomain, Captured = Date(x.sample),
                SearchSource = x.sample.Search?.Gsc?.Source, Start = x.sample.Search?.Gsc?.StartDate,
                End = x.sample.Search?.Gsc?.EndDate, PreviewOnly = graph.Preview,
                OwnedRankAlignment = x.term.Owned.Alignment, OwnedRankingUrls = Join(x.term.Owned.Leaders.Select(r => r.Url))
            }, limit: limit);
        ExcelReport.Add(package, "Demand Landing Pages",
            from x in rows
            from pair in x.term.Pairs
            select new
            {
                pair.Query, pair.Page, TestedPage = graph.Map(pair.Page), x.term.Preferred,
                pair.Impressions, pair.Clicks, Position = pair.Position > 0 ? pair.Position : (double?)null,
                Leader = pair.Impressions > 0 && x.term.Leaders.Contains(pair.Page), SearchSource = x.sample.Search?.Gsc?.Source,
                Start = x.sample.Search?.Gsc?.StartDate, End = x.sample.Search?.Gsc?.EndDate,
                x.scope.Source, x.scope.Market, x.scope.Language, x.scope.Device, x.scope.SiteDomain, Captured = Date(x.sample)
            }, "No paired GSC rows for these scopes. Property totals do not establish landing pages.", limit);

        ExcelReport.Add(package, "Competitor Gaps",
            from x in rows
            let owner = x.term.Owned.Leaders.FirstOrDefault()
            let peer = x.term.Rankings.FirstOrDefault(r => r.Position != null && !r.IsOwned(x.scope))
            from rank in x.term.Rankings.DefaultIfEmpty()
            let prior = rank == null ? null : x.analysis.OlderRanks.GetValueOrDefault((rank.Query, rank.Domain, rank.Url))
            select new
            {
                x.term.Term.Query, x.term.Preferred, ObservedPeerLeader = peer?.Url, ObservedOwnLeader = Join(x.term.Owned.Leaders.Select(r => r.Url)),
                Review = x.term.Owned.Review ?? (peer == null ? "No peer rank observed. Verify export coverage."
                    : owner == null ? "Own position unknown. Check coverage and compare the peer answer to the preferred page."
                    : peer.Position < owner.Position ? "Peer ahead. Compare intent and useful details before revising."
                    : "Monitor observed competitors."),
                Domain = rank?.Domain, RankingUrl = rank?.Url, Position = rank?.Position,
                Status = rank == null ? "No ranking row" : rank.Position == null ? "Reported lost" : "Ranked",
                PriorCapture = Date(x.analysis.Previous), PriorPosition = prior?.Position,
                PositionChange = rank?.Position - prior?.Position, PriorReference = prior?.Reference,
                Reference = rank?.Reference ?? x.sample.RankingFile, KeywordReference = x.term.Term.Reference,
                x.scope.Source, x.scope.Market, x.scope.Language, x.scope.Device, x.scope.SiteDomain, Captured = Date(x.sample),
                OwnedRankAlignment = x.term.Owned.Alignment, MappedOwnedLeaders = Join(x.term.Owned.MappedUrls)
            }, limit: limit);
        WorkbookNavigation.GoTo(package.Workbook.Worksheets["Topic Authority"].Cells["H1"], "Demand Communities", "Demand groups");
    }

    private static string Join(IEnumerable<string> values) => string.Join("\n", values.Order(StringComparer.Ordinal));
    private static string? Date(DemandSample? sample) => sample?.Captured.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
