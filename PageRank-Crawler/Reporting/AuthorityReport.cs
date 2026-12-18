using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal static class AuthorityReport
{
    internal static void Write(Stream stream, RunSnapshot run, AuthorityGraph graph,
        List<AuthorityMatch> matches, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ExcelReport.EnsureLicense();
        using var package = new ExcelPackage(stream);
        var count = graph.Pages.Count;
        var mode = graph.Preview ? "NOINDEX PREVIEW • structure only" :
            count == 0 ? "No eligible pages" : "Indexable pages";
        var reason = graph.Preview ? "Preview excluded from calibration." :
            count == 0 ? "No eligible pages." : "No observations supplied.";
        var method = new List<(string Topic, string Detail)>
        {
            ("Authority v1", $"{mode} • {count} of {run.Pages.Count} snapshot rows • {graph.Edges.Count} directed pairs"),
            ("Origin", graph.Site.GetLeftPart(UriPartial.Authority)),
            ("Crawl started", run.CrawledAt == default ? "Unknown" : run.CrawledAt.ToString("O")),
            ("Scope", "Same origin, robots allowed, HTTP 200 HTML, no capture error. Check Scope for missing MIME assumptions and exclusions."),
            ("Preview", "If all candidate HTML pages are noindex, use direct targets only. No observation joins or claims about live indexing."),
            ("Link selection", $"Kept {graph.FollowedRows} of {run.Links.Count} rows before deduplication. Use the strongest followed region per pair after eligible redirect and canonical folding."),
            ("Equal", "Weight 1 for every retained pair. This measures structural visibility."),
            ("Placement", "Main 1, other or unknown 0.5, nav 0.4, header 0.3, footer 0.15. These are crawler assumptions."),
            ("Discounted", "Divide template weight by √k. k counts distinct winning header, nav or footer sources to that destination. Main and other stay unchanged."),
            ("Normalization", "Outgoing weights are relative within each source. A discount can cancel when all outgoing weights change together. Templates shows k over all possible other pages."),
            ("Main", $"Only saved main placements ({graph.Edges.Count(e => e.MainWeight > 0)} pairs). A main region suggests editorial support but cannot prove it."),
            ("Uncertainty", $"{graph.Edges.Count(e => e.EstimatedPlacement)} pairs have missing or repeated winning placements. Older aggregates can combine a followed menu with a nofollow main link. Check Links."),
            ("Scores", "Local PageRank, 20 iterations, damping 0.85, uniform restart and dangling redistribution. Share divides by the model total."),
            ("Model ranks", "Rank 1 leads. Ranking and calibration use shares rounded to 12 significant digits to reduce floating-point noise. Ties use average rank. Reported shares retain full precision."),
            ("Review", "Authority sorts by rank spread across models. Positive rank loss and share loss indicate lower authority after the stated adjustment. Filter Links by To for source pages."),
            ("Calibration", matches.Count == 0 || graph.Preview || count == 0 ? reason :
                $"{matches.Count(m => m.Page != null)} of {matches.Count} matched. Edits and outcomes must follow {AuthorityCalibration.Cutoff(run):O} UTC (latest crawl start, HTTP end or request start if duration missing). Verify crawl completion."),
            ("Samples", "Each metric uses the same URLs for all models within a cohort. Missing counts matched rows without the metric. Coverage divides sample by all eligible pages. Ties count extra rows beyond distinct values."),
            ("Interpretation", "Spearman uses average ranks for 3+ nonconstant pairs. Lower position is better. Improvement = baseline minus later position, rounded to 6 decimal places. Blank results have no estimate."),
            ("Limits", "Observed crawl only. Match demand, external links and content quality before collecting outcomes. Multiple comparisons, selection and sparse coverage limit interpretation. No Google weights, causal lift or winner inferred.")
        };
        ExcelReport.Add(package, "Method", method.Select(x => new { x.Topic, x.Detail }));
        var guide = package.Workbook.Worksheets["Method"];
        guide.Column(1).Width = 26;
        guide.Column(2).Width = 110;
        for (var row = 2; row <= method.Count + 1; row++) guide.Row(row).Height = 48;

        ExcelReport.Add(package, "Authority", graph.Pages.OrderByDescending(p => p.RankSpread)
            .ThenBy(p => p.Url, StringComparer.Ordinal).Select(p => new
            {
                p.Url, Mode = mode, p.RankSpread, p.TemplateFraction,
                Review = Review(p),
                EqualShare = p.Equal.Share, EqualRank = p.Equal.Rank,
                PlacementShare = p.Placement.Share, PlacementRank = p.Placement.Rank,
                DiscountedShare = p.Discounted.Share, DiscountedRank = p.Discounted.Rank,
                MainShare = p.Main.Share, MainRank = p.Main.Rank,
                DiscountRankLoss = p.Discounted.Rank - p.Placement.Rank,
                DiscountShareLoss = p.Placement.Share - p.Discounted.Share,
                MainRankLossVsEqual = p.Main.Rank - p.Equal.Rank,
                MainShareLossVsEqual = p.Equal.Share - p.Main.Share,
                p.Sources, p.MainSources, p.NavSources, p.HeaderSources, p.FooterSources, p.OtherSources,
                p.TemplateSources, p.EstimatedSources
            }), "No eligible HTML pages. See Scope.");

        token.ThrowIfCancellationRequested();
        ExcelReport.Add(package, "Links", graph.Edges.Select(e => new
        {
            e.From, e.To, e.Region, e.TemplateSources, e.EstimatedPlacement, e.Occurrences, EqualWeight = 1,
            e.PlacementWeight, e.DiscountedWeight, e.MainWeight, e.RecordedTarget, e.Anchor
        }), "No eligible followed pairs.");
        ExcelReport.Add(package, "Templates", graph.Pages.Where(p => p.TemplateSources > 0)
            .OrderByDescending(p => p.TemplateSources).Select(p => new
            {
                p.Url, p.TemplateSources, PossibleSources = count - 1, Reach = (double)p.TemplateSources / (count - 1),
                Multiplier = 1 / Math.Sqrt(p.TemplateSources), p.NavSources, p.HeaderSources, p.FooterSources,
                ProtectedMain = p.MainSources
            }), "No winning menu, header or footer placements.");
        ExcelReport.Add(package, "Scope", graph.Scope);
        token.ThrowIfCancellationRequested();
        ExcelReport.Add(package, "Observations", matches.Select(m =>
        {
            var r = m.Row;
            return new
            {
                r.Url, m.Status, r.Market, r.Device, r.Query, r.Cohort,
                Start = r.Start.ToString("O"), End = r.End.ToString("O"),
                r.Impressions, r.Position, r.VerifiedGooglebotVisits, r.Indexed, r.CanonicalAgreement, r.Relevance,
                BaselineStart = r.BaselineStart?.ToString("O"), BaselineEnd = r.BaselineEnd?.ToString("O"),
                r.BaselinePosition, EditDate = r.EditDate?.ToString("O"), r.EditNote,
                r.Improvement
            };
        }), "No observations supplied.");
        ExcelReport.Add(package, "Calibration", AuthorityCalibration.Compare(graph, matches), reason);

        foreach (var sheet in package.Workbook.Worksheets)
        {
            if (sheet.Dimension.End.Row < 2) continue;
            for (var i = 1; i <= sheet.Dimension.End.Column; i++)
            {
                var header = sheet.Cells[1, i].Text;
                if (header.EndsWith("Share", StringComparison.Ordinal) || header is "Reach" or "TemplateFraction"
                    or "Coverage" or "DiscountShareLoss" or "MainShareLossVsEqual")
                    sheet.Cells[2, i, sheet.Dimension.End.Row, i].Style.Numberformat.Format = "0.0000%";
            }
        }
        token.ThrowIfCancellationRequested();
        package.Save();
    }

    private static string Review(PageAuthority p) => p switch
    {
        { Sources: 0 } => "Check for missing discovery paths.",
        { TemplateFraction: 1 } => "Template only. Check for relevant contextual routes.",
        { MainSources: 0 } => "Inspect placement. No saved main links.",
        { EstimatedSources: > 0 } => "Verify ambiguous regions in Links.",
        _ when p.Main.Rank > p.Equal.Rank => "Check support outside navigation.",
        _ => "Inspect inbound context in Links."
    };
}
