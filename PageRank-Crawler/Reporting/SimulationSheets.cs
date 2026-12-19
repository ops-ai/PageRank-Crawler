using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class SimulationSheets
{
    internal const string Opportunities = "Link Opportunities";
    private const string Simulation = "Authority Simulation";
    internal const int Header = 4;

    internal static void Write(ExcelPackage package, RunSnapshot run, SearchInputs inputs, int limit)
    {
        var result = AuthoritySimulation.Build(run, inputs);
        var graph = result.Graph;
        var candidates = result.Candidates;
        var scope = (graph.Graph.Preview ? "Noindex preview only" : "Indexable HTML") +
            $" · Estimates only · {graph.Before.Depth.Count}/{graph.Graph.Pages.Length} reached from " +
            (graph.Start ?? "unavailable start URL") + ". " +
            $"Shortlist up to 50 per action from {candidates.EligibleAdds} additions and {candidates.EligibleRemoves} removal tests." +
            (candidates.Limited ? " Search stopped at 100,000 comparisons." : "");
        var steps = result.Effects.Where(e => e.Scenario != "Single").ToArray();
        var singles = result.Effects.Where(e => e.Scenario == "Single").ToDictionary(e => e.Candidate.Edit);
        var opportunities = steps.Select(e =>
        {
            var item = e.Candidate;
            var edit = item.Edit;
            var single = singles[edit];
            return new object?[] { "Pending", edit.Action, edit.From, edit.To, item.Anchor, item.Reason,
                e.Step, item.Evidence, item.SharedTerms, item.Preferred ? "Yes" : "No", item.MainInbound,
                item.MainOutbound, $"E{graph.Topics[edit.From] + 1:D4}", $"E{graph.Topics[edit.To] + 1:D4}",
                item.Similarity, graph.Before.Rank[edit.From], single.Before, single.After - single.Before,
                graph.Before.Depth[edit.From], Depth(single.DepthBefore), Depth(single.DepthAfter),
                candidates.Weights.GetValueOrDefault(edit.To), run.CrawledAt.ToString("O"), run.StartUrl };
        });
        WriteRows(Opportunities, Simulation, opportunities,
            "Mark Accept or Reject in Decision. Only Accept exports via whatif reviewed.xlsx --snapshot snapshot.json. Removal rows are stress tests. Verify anchors and context. No website changes.",
            [("Decision", 15), ("Action", 13), ("From", 47), ("To", 47), ("Anchor", 36), ("Editorial reason", 40),
             ("Step", 11), ("Evidence", 50), ("Shared terms", 27), ("Preferred", 16), ("Main links in to target", 16),
             ("Main links out of source", 16), ("Source topic", 16), ("Target topic", 16), ("Neighbor overlap", 17),
             ("Source share", 18), ("Target share", 18), ("Single change", 18), ("Source depth", 15),
             ("Target depth", 15), ("Single depth", 15), ("Target weight", 17), ("Crawl time", 36), ("Start URL", 45)],
            [15, 16, 17, 18, 22]);
        var effects = result.Effects.Select(e => new object?[]
        {
            e.Candidate.Edit.Action, e.Scenario, e.Step, e.Candidate.Edit.From, e.Candidate.Edit.To, e.Marginal,
            e.WeightedAfter - e.WeightedBefore, e.WeightedBefore, e.WeightedAfter, e.Before, e.After, e.After - e.Before,
            Depth(e.DepthBefore), Depth(e.DepthAfter), e.Reached, e.Disconnected, e.Shorter, e.Longer, e.Loss,
            e.LosingPages, e.LargestLoser, e.LargestLoss, e.CohesionBefore, e.CohesionAfter
        });
        WriteRows(Simulation, Opportunities, effects,
            $"Local weighted PageRank. Each action starts fresh. Portfolio includes all steps through the named step. Greedy window {result.Window}. " +
            $"{candidates.Basis} ({candidates.Weights.Count}). Weight 1 + ln(1 + measured page impressions), otherwise 1. " +
            "Marginal uses the portfolio or target if no weights. Cohesion is main weight inside original topics.",
            [("Action", 14), ("Scenario", 17), ("Step", 10), ("From", 46), ("To", 46), ("Marginal", 17),
             ("Weighted change", 17), ("Weighted before", 17), ("Weighted after", 17), ("Target before", 17),
             ("Target after", 17), ("Target change", 17), ("Depth before", 15), ("Depth after", 15), ("Newly reached", 15),
             ("Disconnected", 16), ("Shorter", 14), ("Longer", 14), ("Total losses", 17), ("Losing pages", 15),
             ("Largest loser", 45), ("Largest loss", 17), ("Cohesion before", 17), ("Cohesion after", 17)],
            [6, 7, 8, 9, 10, 11, 12, 19, 22, 23, 24]);

        static object Depth(int? value) => value.HasValue ? value.Value : "Unreached";

        void WriteRows(string name, string other, IEnumerable<object?[]> rows, string notes,
            (string Name, int Width)[] fields, int[] percentages)
        {
            var part = 0;
            foreach (var chunk in rows.Chunk(limit).DefaultIfEmpty([]))
            {
                var sheet = package.Workbook.Worksheets.Add(Part(name, part++));
                sheet.TabColor = Teal;
                sheet.Cells["A1:B1"].Merge = true;
                sheet.Cells["A1"].Value = name;
                Heading(sheet.Cells["A1:B1"], Teal, 13);
                GoTo(sheet.Cells["C1"], other, other);
                GoTo(sheet.Cells["D1"], Summary, "Contents");
                sheet.Cells["A2:G2"].Merge = sheet.Cells["A3:G3"].Merge = true;
                sheet.Cells["A2"].Value = scope;
                sheet.Cells["A3"].Value = notes;
                sheet.Cells["A2:G3"].Style.WrapText = true;
                sheet.Row(1).Height = 32;
                sheet.Row(2).Height = sheet.Row(3).Height = 54;
                for (var i = 0; i < fields.Length; i++)
                {
                    sheet.Column(i + 1).Width = fields[i].Width;
                    sheet.Cells[Header, i + 1].Value = fields[i].Name;
                }
                foreach (var column in percentages) sheet.Column(column).Style.Numberformat.Format = "0.000000%";
                var row = Header;
                foreach (var values in chunk)
                {
                    sheet.Row(++row).Height = 78;
                    for (var i = 0; i < values.Length; i++) sheet.Cells[row, i + 1].Value = values[i];
                }
                Table(sheet, Header, row, fields.Length, 2);
            }
        }
    }
}
