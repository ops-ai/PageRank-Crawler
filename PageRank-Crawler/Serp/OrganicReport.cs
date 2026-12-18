using OfficeOpenXml;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Serp;

internal static class OrganicReport
{
    internal static void Write(OrganicRun run, string directory, RunSnapshot? snapshot, CancellationToken token)
    {
        ExcelReport.EnsureLicense();
        using var book = new ExcelPackage();
        var overview = Sheet("Searches", "Location", "Keyword", "Target rank", "Status", "Organic rows",
            "Comparable above", "Comparable below", "Benchmark stores", "Target URL", "Requested UTC",
            "Provider processed", "Location used", "Source", "Reserved", "Run budget");
        var review = Sheet("Review", "Location", "Keyword", "Finding", "Check", "Target evidence",
            "Supporting sites", "Sites compared", "Next step", "Organic positions and URLs", "Target URL");
        var rows = Sheet("Organic results", "Location", "Keyword", "Position", "Relative to target", "Page type",
            "Result URL", "Result title", "Fetch", "Final URL", "Target URL", "Target rank", "Device", "Requested UTC");
        var pages = Sheet("Page evidence", "Location", "Requested URL", "Fetch", "Final URL", "Checked UTC", "Title", "H1",
            "Body words", "Local title", "Local H1", "Local body", "Price cue", "Hours cue", "Directions cue",
            "JSON-LD types", "Same-host destinations", "Rendering in snapshot", "Inbound in snapshot", "Snapshot UTC");
        var notes = Sheet("Method", "Topic", "Interpretation");
        Add(notes, "Scope", "Mobile organic results only. No Maps, ads, site authority or causal ranking claims.");
        Add(notes, "Rank", "Exact designated URL after tracking and fragment removal. Unseen means no match among retained first-page URLs.");
        Add(notes, "Review", "At least two distinct likely store sites on the same side of the target. Benchmarks have no observed target rank.");
        Add(notes, "Evidence", "Static HTML only. A dash means no cue observed. Blank evidence means unavailable. Check rendered pages before editing.");
        Add(notes, "Classification", "Heuristic from URL and JSON-LD. Verify store, locality, intent and current details. Directories and articles excluded.");
        Add(notes, "Links", "Distinct same-host HTML destinations, up to 2,000 anchors. Optional snapshot counts reflect only that crawl.");
        Add(notes, "Limitations", "Keyword cues can match boilerplate. JSON-LD types do not establish validity. Limited text or blocked pages cannot support a finding.");
        Add(notes, "Collection", $"{run.Source}. Budget counts attempts including interruptions. Search and page timestamps can differ.");

        foreach (var m in run.Plan.Locations)
        {
            var seen = new HashSet<string>();
            void Evidence(string url)
            {
                if (!seen.Add(url) || !run.Pages.TryGetValue(url, out var page)) return;
                var f = page.Facts;
                var prior = snapshot?.Pages.FirstOrDefault(p => !p.GscOnly && p.StatusCode == 200 &&
                    p.Url == page.Final && (p.FinalUrl.Length == 0 || p.FinalUrl == p.Url));
                var rendering = prior?.Document?.Rendered == null ? "Unmeasured" :
                    $"{prior.WordCount} rendered words, {prior.RenderedOnlyLinks} rendered-only links";
                object?[] facts = f == null ? new object?[8] :
                    f.Signals(m).Values.Select(x => x.Length == 0 ? "—" : x).ToArray();
                Add(pages, [m.Location, url, page.Status, page.Final, Stamp(page.CheckedUtc), f?.Title, f?.H1, f?.Words,
                    .. facts, rendering, prior?.InboundLinks, prior == null ? null : Stamp(snapshot!.CrawledAt)]);
            }

            Evidence(m.Target);
            var target = run.Pages.GetValueOrDefault(m.Target);
            foreach (var keyword in run.Plan.Keywords)
            {
                token.ThrowIfCancellationRequested();
                var s = run.Searches.SingleOrDefault(x => x.Keyword == keyword && x.Location == m.Location);
                var rank = s?.Results.FirstOrDefault(r => r.Url == m.Target)?.Position;
                var display = rank?.ToString() ?? (s?.Status == "Success" ? "Unseen" : "Unknown");
                var peers = new List<(Organic Result, Landing Page, string Side)>();
                foreach (var r in s?.Results ?? [])
                {
                    var page = r.Url == null ? null : run.Pages.GetValueOrDefault(r.Url);
                    var kind = r.Url == m.Target ? "Target" : Comparison.Kind(run.Plan, r.Url, page);
                    var side = r.Url == m.Target ? "Target" : rank == null ? "Benchmark" : r.Position < rank ? "Above" : "Below";
                    Add(rows, m.Location, keyword, r.Position, side, kind, r.Url ?? "Withheld", r.Title,
                        page?.Status ?? "Skipped", page?.Final, m.Target, display, "mobile", Stamp(s!.RequestedUtc));
                    if (r.Url != null) Evidence(r.Url);
                    if (kind == "Likely store" && page?.Facts is { Words: >= 10 })
                        peers.Add((r, page, side));
                }

                int Count(string side) => peers.Where(p => p.Side == side).Select(p => Comparison.Site(p.Page.Final)).Distinct().Count();
                Add(overview, m.Location, keyword, display, s?.Status ?? "Unattempted", s?.Results.Length,
                    Count("Above"), Count("Below"), Count("Benchmark"), m.Target,
                    s == null ? null : Stamp(s.RequestedUtc), s?.ProcessedAt, s?.ResolvedLocation, run.Source, run.Searches.Count, run.Budget);

                if (target?.Facts is not { Words: >= 10 } own) continue;
                foreach (var group in peers.GroupBy(p => p.Side))
                {
                    var win = group.Key == "Below";
                    foreach (var (signal, value) in own.Signals(m))
                    {
                        if (win != (value.Length > 0)) continue;
                        var supports = group.Where(p => (p.Page.Facts!.Signals(m)[signal].Length == 0) == win)
                            .DistinctBy(p => Comparison.Site(p.Page.Final)).ToArray();
                        if (supports.Length < 2) continue;
                        var examples = string.Join("\n", supports.Select(p => $"#{p.Result.Position} {p.Result.Url}"));
                        Add(review, m.Location, keyword, win ? "Target advantage" :
                            group.Key == "Above" ? "Repeated gap" : "Benchmark only", signal,
                            win ? value : "Not observed in HTML", supports.Length, Count(group.Key),
                            win ? "Verify and preserve this detail." : Comparison.Actions[signal], examples, m.Target);
                    }
                }
            }
        }

        foreach (var sheet in book.Workbook.Worksheets)
        {
            for (var i = 2; i <= sheet.Dimension.End.Row; i++) sheet.Row(i).Height = 64;
            WorkbookNavigation.Table(sheet, 1, sheet.Dimension.End.Row, sheet.Dimension.End.Column, 1);
        }
        var output = Path.Combine(directory, "organic.xlsx");
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".xlsx";
        try
        {
            book.SaveAs(new FileInfo(temp));
            token.ThrowIfCancellationRequested();
            File.Move(temp, output, true);
        }
        finally { File.Delete(temp); }

        ExcelWorksheet Sheet(string name, params string[] headings)
        {
            var sheet = book.Workbook.Worksheets.Add(name);
            sheet.TabColor = name == "Review" ? WorkbookNavigation.Teal : WorkbookNavigation.Navy;
            for (var i = 0; i < headings.Length; i++)
            {
                sheet.Cells[1, i + 1].Value = headings[i];
                sheet.Column(i + 1).Width = headings[i] switch
                {
                    "Interpretation" => 92,
                    "Next step" or "Organic positions and URLs" => 58,
                    "Keyword" or "Location" or "Title" or "Result title" or "H1" or "Source" => 34,
                    var h when h.Contains("URL") => 46,
                    _ => 21
                };
            }
            return sheet;
        }
    }

    private static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("u");

    private static void Add(ExcelWorksheet sheet, params object?[] cells)
    {
        var row = sheet.Dimension.End.Row + 1;
        for (var i = 0; i < cells.Length; i++)
            sheet.Cells[row, i + 1].Value = cells[i] is string { Length: > 32000 } text ? text[..32000] : cells[i];
    }
}
