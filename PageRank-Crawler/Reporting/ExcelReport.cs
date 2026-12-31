using OfficeOpenXml;
using OfficeOpenXml.Table;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public static class ExcelReport
{
    private static int _licenseSet;

    public static void Write(RunSnapshot snapshot, string path) => WriteCopies(snapshot, [path]);

    internal static void WriteCopies(RunSnapshot snapshot, IReadOnlyList<string> paths, NeighborhoodInputs? inputs = null,
        IReadOnlyList<HistoryRow>? history = null, CancellationToken cancellationToken = default, Action? beforeCommit = null,
        int dataRowsPerSheet = WorkbookNavigation.MaxDataRows)
    {
        if (dataRowsPerSheet is < 1 or > WorkbookNavigation.MaxDataRows)
            throw new ArgumentOutOfRangeException(nameof(dataRowsPerSheet));
        if (paths.Count is < 1 or > 2)
            throw new ArgumentException("Specify one or two report paths.", nameof(paths));

        cancellationToken.ThrowIfCancellationRequested();
        var destinations = paths.Select(Path.GetFullPath).ToArray();
        var staged = destinations.Select(path =>
            Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.xlsx")).ToArray();
        try
        {
            Render(snapshot, staged[0], inputs ?? new(), history, dataRowsPerSheet);
            cancellationToken.ThrowIfCancellationRequested();
            using (var check = new ExcelPackage(new FileInfo(staged[0])))
            {
                var sheets = check.Workbook.Worksheets;
                var summary = sheets[WorkbookNavigation.Summary]
                    ?? throw new InvalidDataException("Rendered workbook has no crawl summary.");
                var expected = sheets.Where(s => s != summary).Select(s => $"'{s.Name.Replace("'", "''")}'!A1");
                var contents = summary.Cells[3, 1, 2 + WorkbookNavigation.ContentRows(sheets), 3]
                    .Select(c => c.Hyperlink).OfType<ExcelHyperLink>();
                if (!contents.Select(link => link.ReferenceAddress).SequenceEqual(expected))
                    throw new InvalidDataException("Crawl Summary contents do not match the rendered worksheets.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Unix renames may succeed even while another .NET process has exclusive access.
            foreach (var path in destinations)
                if (File.Exists(path)) File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete).Dispose();

            if (paths.Count == 1)
            {
                beforeCommit?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(staged[0], destinations[0], overwrite: true);
                return;
            }

            File.Copy(staged[0], staged[1]);
            cancellationToken.ThrowIfCancellationRequested();
            PublishPair(staged, destinations, cancellationToken, beforeCommit);
        }
        finally
        {
            foreach (var path in staged) File.Delete(path);
        }
    }

    private static void PublishPair(string[] staged, string[] destinations, CancellationToken cancellationToken, Action? beforeCommit)
    {
        // Keep the old first report until both sibling renames succeed.
        var backup = staged[0] + ".bak";
        var existing = File.Exists(destinations[0]);
        if (existing) File.Replace(staged[0], destinations[0], backup);
        else File.Move(staged[0], destinations[0]);

        try
        {
            beforeCommit?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged[1], destinations[1], overwrite: true);
        }
        catch
        {
            if (existing) File.Move(backup, destinations[0], overwrite: true);
            else File.Delete(destinations[0]);
            throw;
        }

        if (existing) File.Delete(backup);
    }

    private static void Render(RunSnapshot snapshot, string path, NeighborhoodInputs inputs, IReadOnlyList<HistoryRow>? history, int limit)
    {
        EnsureLicense();
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var package = new ExcelPackage(stream);
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        var evidence = SnapshotEvidence.For(snapshot);
        if (inputs.Search.Profile == AnalysisProfile.Quick)
        {
            var overview = package.Workbook.Worksheets.Add(WorkbookNavigation.Summary);
            Add(package, "Page Stats", snapshot.Pages.Select(p => new
            {
                p.Url, p.StatusCode, p.FinalUrl, p.Indexable, p.IndexableReason, p.Canonical,
                p.RobotsAllowed, p.InSitemap, p.ClickDepth, p.InboundLinks, p.OutboundLinks,
                PageRank = PageRankSheet.Raw(p), IndexablePageRank = PageRankSheet.Indexable(p),
                p.Title, p.Error, p.GscOnly, Performance = PerformanceStatus(p),
                Clicks = PerformanceValue(p, p.Clicks), Impressions = PerformanceValue(p, p.Impressions)
            }), limit: limit);
            Add(package, "Issue Detail", snapshot.Issues.Select(i => new { i.Code, i.Url, i.Detail, i.Priority }),
                "No source issues were recorded.", limit);
            Finish(overview, []);
            return;
        }

        var findings = FindingBuilder.Build(snapshot);
        // Even without planning tabs, link repairs must respect known closures and conflicting identities.
        var sites = StoreCoverage.Build(snapshot, inputs, cities: inputs.Mode == LocationMode.Cities);
        var ranked = FindingPriority.Rank(snapshot, findings, sites);
        var historyRows = history ?? FindingHistory.Compare(snapshot, []);
        var signals = NegativeSignalSheet.Build(ranked, historyRows, limit);
        var destinations = ActionSheets.Write(package, ranked, limit, signals);
        PageRankSheet.Write(package, snapshot.Pages, ranked, limit);
        TopicSheets.Write(package, snapshot, limit);
        RouteSheets.Write(package, snapshot, inputs.Search, sites, limit);
        NegativeSignalSheet.Write(package, signals, destinations, limit);
        SearchSheets.Write(package, snapshot, inputs.Search, sites, limit);
        DemandSheets.Write(package, snapshot, inputs.Search, limit);
        var summary = package.Workbook.Worksheets[WorkbookNavigation.Summary];
        if (inputs.Mode == LocationMode.Cities)
            CitySheets.Write(package, snapshot, sites, limit);
        else if (inputs.Mode == LocationMode.Neighborhoods)
            NeighborhoodSheets.Write(package, NeighborhoodPlanner.Build(snapshot, inputs, sites), limit);
        if (inputs.Mode != LocationMode.Off)
            StoreCoverage.Write(package, sites, limit);
        HistorySheet.Write(package, historyRows, destinations, limit);
        var decisions = findings.SelectMany(f => f.Issues.Select(issue => (issue, f)))
            .DistinctBy(pair => pair.issue).ToDictionary(pair => pair.issue, pair => pair.f);
        var issues = snapshot.Issues.Select(issue =>
        {
            var finding = decisions.GetValueOrDefault(issue);
            if (finding == null && !FindingBuilder.CoverageOnly(issue.Code, pages.GetValueOrDefault(issue.Url)))
                throw new InvalidDataException($"No decision for source issue {issue.Code}.");
            return new
            {
                issue.Code, issue.Url, issue.Detail, issue.Priority, ID = finding?.Id,
                Decision = finding == null ? "Coverage only (unmeasured PageRank or performance)"
                    : finding.List == WorkList.Fix ? WorkbookNavigation.Fix : WorkbookNavigation.Review
            };
        }).ToList();
        void AddRows<T>(string name, IEnumerable<T> rows, string empty = "No matching rows recorded in this snapshot.") =>
            Add(package, name, rows, empty, limit);

        AddRows("Issue Detail", issues, "No source issues were recorded.");
        AddRows("Page Stats", snapshot.Pages.Select(PageStatRow.From));
        if (snapshot.EvidenceVersion != null)
        {
            AddRows("Crawl Evidence", snapshot.Pages.Where(p => p.Diagnostics != null).Select(p =>
            {
                var document = evidence.Document(p);
                return new
                {
                    p.Url, p.Diagnostics!.Template, p.Diagnostics.Representation, p.Diagnostics.RegistrableDomain,
                    FetchStatus = p.Http?.Status, BodyBytes = p.Http?.DecodedBytesRead, BodyTruncated = p.Http?.BodyTruncated,
                    AddedTokens = document?.NewRenderedTokens, SampleLimitReached = SiteDiagnostics.Effective(document)?.SampleLimitReached,
                    Findings = string.Join(", ", p.Diagnostics.Findings),
                    RawSampleCapped = document?.Raw?.SampleLimitReached,
                    RenderedSampleCapped = document?.Rendered?.SampleLimitReached,
                    TokenComparisonPartial = document?.TokenComparisonPartial, BrowserResponsesCapped = document?.BrowserResponsesCapped
                };
            }));
            AddRows("Content", snapshot.Pages.Where(p => p.Diagnostics != null)
                .SelectMany(p => p.Diagnostics!.Findings.Select(f => (p.Url, p.Diagnostics.Template, Finding:f)))
                .GroupBy(r => (r.Template, r.Finding)).Select(g => new {
                    g.Key.Template, g.Key.Finding, UrlCount = g.Count(), ExampleUrl = g.First().Url,
                    SuggestedEdit = g.Key.Finding.Contains("title") ? "Review the page title and its template." : "Review the meta description and its template."
                }));
        }
        AddRows("Raw vs Rendered", snapshot.Pages.Where(page => page.TitleDiffers || page.CanonicalDiffers || page.MetaRobotsDiffers || page.RenderedOnlyLinks > 0 || page.WordCount != page.RawWordCount).Select(RawRenderedRow.From));
        AddRows("Robots Blocked", snapshot.Pages.Where(page => !page.RobotsAllowed).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.InSitemap ? "In sitemap" : "Discovered from a link" }));
        AddRows("Redirects & Canonicals", RedirectRows(snapshot));
        AddRows("Orphan Pages", snapshot.Pages.Where(page => page.InSitemap && page.InboundLinks == 0 && !page.Url.Equals(snapshot.StartUrl, StringComparison.Ordinal)).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.IndexableReason }));
        AddRows("Crawl Traps", snapshot.Patterns.Where(pattern => pattern.Discovered > 1).Select(pattern => new PatternRow { Pattern = pattern.Pattern, Discovered = pattern.Discovered, Crawled = pattern.Crawled }));
        AddRows("Near Duplicates", snapshot.Duplicates.Select(duplicate => new DuplicateRow { Url = duplicate.Url, OtherUrl = duplicate.OtherUrl, Distance = duplicate.Distance, Title = duplicate.Title }));
        AddRows("Structured Data", snapshot.Pages.Where(page => page.JsonLdTypes.Length > 0 || snapshot.Issues.Any(issue => issue.Code == "missing-structured-data" && issue.Url == page.Url)).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.JsonLdTypes.Length == 0 ? "Missing expected type" : page.JsonLdTypes }));
        var inbound = CountLinks(snapshot.Links.Where(l => !l.External), l => l.To, pages, "Inbound");
        var outbound = CountLinks(snapshot.Links, l => l.From, pages, "Outbound (includes external)");
        AddRows("Internal Links", inbound.Concat(outbound));
        AddRows("Link Detail", snapshot.Links, "No source or target links were saved.");
        if (snapshot.Suggestions.Count > 0)
            AddRows("Link Suggestions", snapshot.Suggestions);

        const string noKeywords = "No keyword rows saved. Check the keyword input and crawl coverage.";
        AddRows("Keyword Coverage", KeywordCoverage(snapshot.KeywordHits),
            snapshot.KeywordHits.Count == 0 ? noKeywords : "No positive keyword matches in saved rows.");
        AddRows("Keyword Targeting", Targeting(snapshot, pages), noKeywords);

        if (snapshot.GscImported)
        {
            AddRows("GSC Breakdown Sample", snapshot.SearchBreakdowns.Take(ReferenceSheets.SampleLimit).Select(row => new
            {
                row.SearchType, row.Dimension, row.Key, row.Page, row.Clicks, row.Impressions, row.Ctr, row.Position,
                Scope = SearchScope(row.Page), Source = row.Source ?? snapshot.Gsc?.Source
            }));
            AddRows("Query Coverage Sample", snapshot.QueryCoverage.Take(ReferenceSheets.SampleLimit).Select(q => new
            {
                q.Page, q.Query, q.Impressions, q.DistinctQueryTerms, q.TitleFraction, q.DescriptionFraction, q.CombinedFraction,
                TitleTerms = string.Join(" ", q.MatchedTitleTerms), DescriptionTerms = string.Join(" ", q.MatchedDescriptionTerms),
                UrlTerms = string.Join(" ", q.MatchedUrlTerms), q.KeywordMatcherTitleMatch
            }));
            AddRows("Title Match", snapshot.TitleMatch);
            AddRows("GSC Pages", snapshot.Pages.Where(page => HasPerformance(page) ||
                page.CoverageState.Length > 0 || page.IndexVerdict.Length > 0 || page.GoogleCanonical.Length > 0 ||
                page.LastCrawlTime.Length > 0 || page.InspectedAt != null).Select(GscPageRow.From));
            AddRows("GSC Queries", snapshot.Queries.Select(query => new
            {
                query.Query, query.Page, query.Clicks, query.Impressions, query.Ctr, query.Position,
                Scope = SearchScope(query.Page), Source = snapshot.Gsc?.Csv != null ? "Queries.csv" : snapshot.Gsc?.Source
            }));
            AddRows("Opportunities", issues.Where(issue => issue.Code is "high-pagerank-low-impressions"
                or "striking-distance" or "indexable-not-indexed" or "google-canonical-mismatch"
                or "query-missing-from-keywords" or "gsc-page-not-crawled").Select(issue => new
            {
                issue.Code, issue.Url, issue.Detail, issue.Priority, issue.ID, issue.Decision, Scope = SearchScope(issue.Url)
            }));
        }

        ReferenceSheets.Write(package, snapshot);
        Finish(summary, issues.Where(i => i.ID == null).CountBy(i => i.Code).ToDictionary());

        void Finish(ExcelWorksheet sheet, Dictionary<string, int> unmeasured)
        {
            AddSummary(sheet, snapshot, unmeasured, inputs);
            ContinueLongText(package, limit);
            WorkbookNavigation.Contents(sheet, package.Workbook.Worksheets);
            package.Save();
        }
    }

    public static void WriteDiff(DiffResult diff, string path)
    {
        EnsureLicense();
        using var stream = new FileStream(path, FileMode.Create);
        using var package = new ExcelPackage(stream);
        Add(package, "Pages Added", diff.Added);
        Add(package, "Pages Removed", diff.Removed);
        Add(package, "Changed", diff.Changed);
        Add(package, "PageRank Movers", diff.Movers.Select(m => new
        {
            m.Url, BeforeIndexableShare = m.Before, AfterIndexableShare = m.After, ShareChange = m.Delta
        }));
        foreach (var sheet in package.Workbook.Worksheets.Where(s => s.Name.StartsWith("PageRank Movers", StringComparison.Ordinal)))
            if (sheet.Dimension.End.Row > 1)
                sheet.Cells[2, 2, sheet.Dimension.End.Row, 4].Style.Numberformat.Format = "0.0000%";
        Add(package, "Issues Opened", diff.Opened);
        Add(package, "Issues Closed", diff.Closed);
        package.Save();
    }

    public static void WriteWhatIf(IReadOnlyList<WhatIfRow> rows, IReadOnlyCollection<string> warnings, string path)
    {
        EnsureLicense();
        using var stream = new FileStream(path, FileMode.Create);
        using var package = new ExcelPackage(stream);
        Add(package, "PageRank Delta", rows);
        Add(package, "Warnings", warnings.Select(warning => new UrlDetailRow { Url = "", Detail = warning }));
        package.Save();
    }

    internal static void EnsureLicense()
    {
        if (Interlocked.Exchange(ref _licenseSet, 1) == 0)
            ExcelPackage.License.SetNonCommercialOrganization("PageRank-Crawler");
    }

    private static void AddSummary(ExcelWorksheet sheet, RunSnapshot snapshot,
        Dictionary<string, int> unmeasured, NeighborhoodInputs inputs)
    {
        var evidence = SnapshotEvidence.For(snapshot);
        sheet.TabColor = WorkbookNavigation.Navy;
        sheet.View.ShowGridLines = false;
        sheet.Column(1).Width = 40;
        sheet.Column(2).Width = 34;
        sheet.Column(3).Width = 46;
        sheet.Column(4).Width = 46;
        sheet.Column(3).Style.WrapText = true;
        sheet.Column(4).Style.WrapText = true;

        sheet.Cells["A1:C1"].Merge = true;
        sheet.Cells["A1"].Value = $"{snapshot.Host} · Crawl Summary";
        WorkbookNavigation.Heading(sheet.Cells["A1:C1"], sheet.TabColor, 15);
        sheet.Row(1).Height = 32;
        sheet.Cells["A2"].Value = "Workbook contents";
        sheet.Cells["A2"].Style.Font.Bold = true;
        sheet.Row(2).Height = 23;
        var row = 4; // Reserve space for contents after all continuations are known.

        void Heading(string text)
        {
            sheet.Cells[row, 1].Value = text;
            WorkbookNavigation.Heading(sheet.Cells[row, 1, row, 4], sheet.TabColor);
            sheet.Row(row).Height = 23;
            row++;
        }

        void Line(string label, object value)
        {
            sheet.Cells[row, 1, row, 2].Style.WrapText = true;
            if (label.Length > 35 || value is string text && text.Length > 30)
                sheet.Row(row).Height = 48;
            sheet.Cells[row, 1].Value = label;
            sheet.Cells[row, 2].Value = value;
            sheet.Cells[row, 2].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Left;
            row++;
        }

        void Note(string text)
        {
            sheet.Cells[row, 1, row, 4].Merge = true;
            sheet.Cells[row, 1].Value = text;
            sheet.Cells[row, 1].Style.WrapText = true;
            sheet.Row(row).Height = Math.Clamp(16 * text.Split('\n').Sum(line => 1 + line.Length / 120), 32, 408);
            row++;
        }

        var crawled = snapshot.Pages.Where(page => !page.GscOnly).ToList();
        var fetched = crawled.Where(page => page.StatusCode > 0).ToList();
        void CrawlCounts()
        {
            Line("Crawled", snapshot.CrawledAt == default ? "Unknown" : snapshot.CrawledAt.ToString("O"));
            Line("Start URL", snapshot.StartUrl);
            Line("URLs fetched", fetched.Count);
            Line("Returned a page (200)", fetched.Count(page => page.StatusCode == 200));
            Line("Indexable pages", crawled.Count(page => page.Indexable));
            Line("Marked noindex", crawled.Count(page => page.IndexableReason == "noindex"));
            Line("Canonical points to another URL", crawled.Count(page => page.IndexableReason == "canonicalized"));
            Line("Redirects", fetched.Count(page => page.StatusCode is >= 300 and < 400));
            foreach (var group in fetched.Where(p => p.StatusCode >= 400).GroupBy(p => p.StatusCode).OrderBy(g => g.Key))
                Line($"HTTP {group.Key}", group.Count());
            Line("Errors (4xx and 5xx)", fetched.Count(page => page.StatusCode >= 400));
            Line("Blocked by robots.txt", crawled.Count(page => !page.RobotsAllowed));
            Line("URLs in the sitemap", crawled.Count(page => page.InSitemap));
            Line("Indexable pages missing from the sitemap", crawled.Count(page => page.Indexable && !page.InSitemap));
        }

        Heading("Workbook scope");
        Line("Analysis profile", inputs.Search.Profile.ToString().ToLowerInvariant());
        if (inputs.Search.Profile == AnalysisProfile.Quick)
        {
            Note("Page Stats shows technical checks, saved graph scores and available search metrics. Issue Detail lists raw observations. Verify coverage before acting on priorities.");
            Note("Skipped finding review and history, topic analysis, search and location planning, link recommendations, simulations and detailed evidence sheets. Replay with --profile full for the complete audit.");
            Line("Location input mode", inputs.Mode.ToString());
            if (inputs.DiscoveryNote.Length > 0) Note(inputs.DiscoveryNote);
            Line("Input keywords", snapshot.Keywords.Count);
            Line("Original issue rows", snapshot.Issues.Count);
            Heading("Crawl");
            CrawlCounts();
            Heading("Search Console");
            if (snapshot.GscImported)
            {
                Line("Source", snapshot.Gsc is { Source.Length: > 0 } source ? source.Source : "Unknown");
                if (snapshot.Gsc is { StartDate.Length: > 0 } import)
                    Line("Period", $"{import.StartDate} to {import.EndDate}");
                Note("Blank metrics are unmeasured. GscOnly marks URLs that Search Console reported but the crawl did not reach. Crawl counts exclude these URLs.");
            }
            else Note("Not imported.");
            return;
        }
        Note(inputs.Search.Profile == AnalysisProfile.Standard
            ? "Includes the audit, finding history and topic analysis. Skipped Link Opportunities and Authority Simulation."
            : "Includes the audit, finding history, topic analysis, Link Opportunities and Authority Simulation.");
        Heading("Crawl");
        if (snapshot.EvidenceVersion != null)
        {
            Line("Evidence catalog", snapshot.EvidenceVersion);
            Line("Pages with captured documents", crawled.Count(p => evidence.Document(p) != null));
            Line("Pages with a capped document sample", crawled.Count(p => SiteDiagnostics.Effective(evidence.Document(p))?.SampleLimitReached == true));
            if (snapshot.Limits is { } limits)
                Line("Configured crawl limits", $"{limits.MaxPages} URLs, depth {limits.MaxDepth}, {limits.MaxPerPattern} per URL pattern, {limits.PerDocumentSample} per DOM collection");
            Note("Field Reference lists snapshot paths and units. Missing observations are unavailable.");
            Line("Incomplete response bodies", crawled.Count(p => p.Http?.BodyTruncated == true));
            Line("Incomplete token comparisons", crawled.Count(p => evidence.Document(p)?.TokenComparisonPartial == true));
        }
        if (snapshot.PhaseTwoVersion != null)
        {
            Line("Measurement catalog", snapshot.PhaseTwoVersion);
            Note("Measurement Samples shows up to 12 values per metric. Field Reference counts all retained observations, including repeated raw and rendered captures.");
        }
        if (snapshot.Visibility != null)
            Line("Visibility observations", snapshot.Visibility.Findings.Count);
        else Note("Visibility check coverage is unavailable for this snapshot.");
        Line("Location planning", inputs.Mode.ToString());
        Line("Input keywords", snapshot.Keywords.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Line("Keywords with saved crawl matches", snapshot.KeywordHits.Select(h => h.Keyword).Distinct(StringComparer.Ordinal).Count());
        if (snapshot.Keywords.Count > 0)
            Note("Keyword Targeting includes the current keyword list and saved crawl evidence. Changing the list for a report does not rescan pages.");
        else if (inputs.Mode != LocationMode.Off)
            Note("No input keywords available for local analysis. Supply a keyword list with --keywords to evaluate targets and matching queries.");
        if (inputs.Mode == LocationMode.Neighborhoods)
        {
            Line("Maximum radius (mi)", inputs.RadiusMiles);
            Line("Locations requested per area", inputs.LocationCount);
            Line("Neighborhoods in inventory", inputs.Areas.Count);
            Note("Competing neighborhoods share one or more selected locations. The number in parentheses counts shared locations.");
            if (inputs.DiscoveryNote.Length > 0) Note(inputs.DiscoveryNote);
            else if (inputs.Areas.Count == 0) Note("No neighborhood reference points available.");
        }
        if (inputs.Mode != LocationMode.Off)
        {
            Note("Opportunity requires an eligible location and no conflicting reference points for High or Medium. High indicates observed local demand. Medium indicates a local target without confirmed demand. Other areas rank Low.");
            Note("Suggested keywords and URLs are proposals. Up to five suggestions are shown. GSC metrics cover matching saved queries only. Never add property and page counts or sum overlapping markets.");
            Note("Average position is weighted by impressions within each scope. Blank cells indicate unavailable data, including incomplete position evidence.");
        }
        if (inputs.Mode == LocationMode.Cities)
            Note("Cities use structured address locality, region and country. Distances and municipal boundaries are not inferred.");
        if (inputs.Mode != LocationMode.Off && inputs.Stores.Count == 0 && !snapshot.Pages.Any(p => evidence.Study(p).Any(r => r.Kind == "owner")))
            Note("Store coverage uses crawl evidence only, plus any saved visibility checks. No independent store inventory supplied.");
        if (snapshot.OptionalImports == null) Note("Optional import coverage is unavailable for this snapshot.");
        if (snapshot.GscImported)
            Line("Breakdown / query coverage rows (first 10,000 of each in workbook)", $"{snapshot.SearchBreakdowns.Count} / {snapshot.QueryCoverage.Count}");
        CrawlCounts();
        row++;

        Heading("Search Console");
        var gsc = snapshot.Gsc;
        if (!snapshot.GscImported)
        {
            Note("Not imported. Run the gsc command to add clicks, impressions and the Opportunities sheet.");
        }
        else
        {
            if (gsc != null)
            {
                Line("Source", gsc.Source.Length > 0 ? gsc.Source : "Unknown");
                if (gsc.Csv is { } csv)
                {
                    Line("Search type", csv.Filter("Search type") ?? "Unspecified");
                    Line("Date filter", csv.Filter("Date") ?? "Unspecified");
                    foreach (var filter in csv.Filters.Where(f => !f.Key.Equals("Search type", StringComparison.OrdinalIgnoreCase)
                        && !f.Key.Equals("Date", StringComparison.OrdinalIgnoreCase)))
                        Line($"Export filter · {filter.Key}", filter.Value);
                    Note("Manual export. File counts are before host filtering. The period and property totals come from Chart.csv under the export filters.");
                    foreach (var (file, count) in csv.FileRows)
                        Line(file, count switch { null => "Missing", 0 => "Supplied, no rows", 1 => "1 row", _ => $"{count} rows" });
                    Line("Page rows kept for crawled hosts", gsc.PageRows);
                    Note("Queries, dates, countries, devices and search appearances describe the property. Do not add these breakdowns together or assign them to pages.");
                }
                if (gsc.StartDate.Length > 0)
                    Line("Period", $"{gsc.StartDate} to {gsc.EndDate}");
                if (gsc.PropertyTotalsObserved == true || gsc.Impressions > 0 || gsc.Clicks > 0)
                {
                    Line("Clicks, whole property", gsc.Clicks);
                    Line("Impressions, whole property", gsc.Impressions);
                }
                else Note("Property totals are unavailable for this import.");
            }

            else Note("The saved import lacks source and period details.");
            var joined = snapshot.Pages.Where(page => page.Impressions > 0 || page.Clicks > 0).ToList();
            Line($"URLs on {snapshot.Host} with impressions", joined.Count);
            Line("Clicks on those URLs", MetricTotal(joined, page => page.Clicks));
            Line("Impressions on those URLs", MetricTotal(joined, page => page.Impressions));
            Line("Verified page performance rows", snapshot.Pages.Count(p => p.HasSearchPerformanceRow == true));
            Note("Blank performance cells are unmeasured. A recorded zero requires a verified performance row. Legacy nonzero values retain their original scope.");
            Line("Query rows", snapshot.Queries.Count);
            var unreached = snapshot.Pages.Where(page => page.GscOnly).ToList();
            if (unreached.Count > 0)
            {
                var gone = unreached.Where(page => page.StatusCode >= 400).ToList();
                Line("URLs Google shows that the crawl did not reach", unreached.Count);
                Line("Of those, now returning an error", gone.Count);
                Line("Clicks on the URLs returning an error", MetricTotal(gone, page => page.Clicks));
            }

            if (gsc != null)
            {
                foreach (var host in gsc.OtherHosts)
                    Line($"Left out: {host.Host}", $"{host.Urls} URLs, {host.Clicks:#,0} clicks");
                if (gsc.OtherHosts.Count > 0)
                    Note("Page metrics exclude hosts outside the crawl. Property totals and property-level queries retain the original scope.");
                if (!gsc.QueriesHavePages)
                    Note("This source lists queries without the page that ranked, so query rows have no URL.");
                if (!gsc.HasInspections)
                    Note("This source has no URL inspection data, so indexable-not-indexed and google-canonical-mismatch are not checked.");
            }
        }

        row++;
        Heading("Issues by type");
        Line("Original issue rows", snapshot.Issues.Count);
        Note("Issue Detail preserves original codes, URLs, details and priority. Match the ID to the work lists. Coverage-only rows are excluded from decision counts.");
        var header = row;
        sheet.Cells[row, 1].Value = "Issue";
        sheet.Cells[row, 2].Value = "Rows";
        sheet.Cells[row, 3].Value = "What it means";
        sheet.Cells[row, 4].Value = "What to do";
        sheet.Cells[header, 1, header, 4].Style.Font.Bold = true;
        row++;
        foreach (var group in snapshot.Issues.GroupBy(issue => issue.Code, StringComparer.Ordinal).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal))
        {
            sheet.Cells[row, 1].Value = group.Key;
            sheet.Cells[row, 2].Value = group.Count();
            sheet.Cells[row, 2].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Left;
            if (unmeasured.TryGetValue(group.Key, out var unknown))
            {
                sheet.Cells[row, 3].Value = $"{unknown} rows have unmeasured PageRank or performance. The issue is unverified for those pages.";
                sheet.Cells[row, 4].Value = "Check score and performance coverage first. Review only verified rows in Needs Review.";
            }
            else
            {
                sheet.Cells[row, 3].Value = IssueGuide.Meaning(group.Key);
                sheet.Cells[row, 4].Value = IssueGuide.Action(group.Key);
            }
            sheet.Cells[row, 1, row, 4].Style.WrapText = true;
            row++;
        }

        if (snapshot.Issues.Count == 0)
            Note("None");

        sheet.Cells[1, 1, row, 4].Style.VerticalAlignment = OfficeOpenXml.Style.ExcelVerticalAlignment.Top;
    }

    internal static void Add<T>(ExcelPackage package, string name, IEnumerable<T> rows,
        string empty = "No matching rows recorded in this snapshot.", int limit = WorkbookNavigation.MaxDataRows)
    {
        var index = 0;
        foreach (var batch in rows.Chunk(limit))
            AddPart(package, name, index++, batch, empty);
        if (index == 0) AddPart<T>(package, name, 0, [], empty);
    }

    private static void AddPart<T>(ExcelPackage package, string name, int index, T[] list, string empty)
    {
        var sheet = package.Workbook.Worksheets.Add(WorkbookNavigation.Part(name, index));
        sheet.TabColor = name switch
        {
            "Data Sources" or "Field Reference" or "Measurement Samples" => System.Drawing.Color.DimGray,
            "Internal Links" or "Link Detail" or "Link Suggestions" => WorkbookNavigation.Teal,
            "Content" or "Raw vs Rendered" or "Keyword Coverage" or "Keyword Targeting" => WorkbookNavigation.Amber,
            _ => WorkbookNavigation.Navy
        };
        sheet.View.ShowGridLines = false;
        if (list.Length == 0)
        {
            sheet.Cells["A1"].Value = empty;
            sheet.Column(1).Width = 75;
            sheet.Cells["A1"].Style.WrapText = true;
            sheet.Row(1).Height = 36;
            return;
        }

        sheet.Cells["A1"].LoadFromCollection(list, true, TableStyles.Medium4);
        sheet.View.FreezePanes(2, 2);
        try
        {
            sheet.Cells[1, 1, Math.Min(list.Length + 1, 150), sheet.Dimension.End.Column].AutoFitColumns(18, 65);
        }
        catch (Exception)
        {
            // AutoFit needs libgdiplus on macOS.
            sheet.DefaultColWidth = 32;
        }
        sheet.Cells[sheet.Dimension.Address].Style.WrapText = true;
        sheet.Row(1).Height = 36;
        sheet.Tables[0].ShowFilter = true;
    }

    // Keep the observation row and its counts intact. A stable key identifies the full value
    // even after either table has been sorted. The formula contains only workbook-defined names.
    private static void ContinueLongText(ExcelPackage package, int limit)
    {
        ExcelWorksheet? chunks = null;
        var index = 0;
        var row = 1;
        var number = 0;
        foreach (var sheet in package.Workbook.Worksheets.ToArray())
        {
            HashSet<string>? reserved = null;
            var table = sheet.Tables.FirstOrDefault();
            var header = table?.Address.Start.Row ?? 1;
            var id = table?.Columns.FirstOrDefault(c => c.Name is "ID" or "Area ID");
            foreach (var cell in sheet.Cells)
            {
                if (cell.Value is not string text || (text.Length <= 32767 && text.AsSpan().Count('\n') <= 253))
                    continue;
                // MATCH ignores case. Reserve literal labels above and below this cell before
                // assigning the first key, since sorting can bring any literal to the top.
                const string prefix = "Full text #";
                reserved ??= sheet.Cells.Select(c => c.Value).OfType<string>()
                    .Where(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                string key;
                do key = $"{prefix}{++number}"; while (reserved.Contains(key));
                var column = ExcelCellAddress.GetColumnLetter(cell.Start.Column);
                var field = table == null ? column : sheet.Cells[header, cell.Start.Column].Text;
                var idCell = id == null ? null : sheet.Cells[cell.Start.Row, id.Position + 1];
                var finding = idCell?.Value;
                if (id?.Name == "Area ID" && (idCell!.Hyperlink != null || finding is string areaId &&
                    (areaId.Length > 32767 || areaId.AsSpan().Count('\n') > 253)))
                {
                    var keyCell = sheet.Cells[cell.Start.Row, table!.Address.End.Column];
                    var areaKey = keyCell.GetValue<int>();
                    if (sheet.Name.StartsWith("Neighborhood Queries", StringComparison.Ordinal)) areaKey /= 2;
                    finding = $"Area key {areaKey}";
                }
                var part = 0;
                foreach (var chunk in TextChunks(text))
                {
                    if (chunks == null || row > limit)
                    {
                        if (chunks != null)
                        {
                            WorkbookNavigation.Table(chunks, 1, row, 7, 1);
                            chunks.Column(8).Width = 20;
                            WorkbookNavigation.GoTo(chunks.Cells["H1"], WorkbookNavigation.Part("Long Text", index), "Next text sheet");
                        }
                        chunks = package.Workbook.Worksheets.Add(WorkbookNavigation.Part("Long Text", index++));
                        chunks.TabColor = WorkbookNavigation.Navy;
                        string[] labels = ["Key", "Worksheet", "Field", "ID", "Part", "Text", "Return"];
                        int[] widths = [22, 27, 30, 24, 14, 95, 22];
                        for (int i = 0; i < labels.Length; i++)
                        {
                            chunks.Cells[1, i + 1].Value = labels[i];
                            chunks.Column(i + 1).Width = widths[i];
                        }
                        row = 1;
                    }
                    if (part == 0) WorkbookNavigation.GoTo(sheet.Cells[cell.Address], chunks.Name, key);
                    chunks.Cells[++row, 2].Value = sheet.Name;
                    chunks.Cells[row, 3].Value = field;
                    chunks.Cells[row, 4].Value = finding;
                    chunks.Cells[row, 5].Value = ++part;
                    chunks.Cells[row, 6].Value = chunk;
                    chunks.Row(row).Height = 280;
                    WorkbookNavigation.Link(chunks.Cells[row, 7], sheet.Name, key, "Back to value", column);
                }
            }
        }
        if (chunks != null) WorkbookNavigation.Table(chunks, 1, row, 7, 1);
    }

    private static IEnumerable<string> TextChunks(string text)
    {
        for (int start = 0; start < text.Length;)
        {
            var end = start;
            var lines = 1;
            while (end < text.Length && end - start < 1024 && lines < 16)
                if (text[end++] == '\n') lines++;
            if (char.IsHighSurrogate(text[end - 1]) && end < text.Length && char.IsLowSurrogate(text[end])) end--;
            yield return text[start..end];
            start = end;
        }
    }

    private static IEnumerable<LinkCountRow> CountLinks(IEnumerable<SnapshotLink> links, Func<SnapshotLink, string> key, Dictionary<string, SnapshotPage> pages, string direction)
    {
        return links.GroupBy(key, StringComparer.Ordinal)
            .Select(group => new LinkCountRow
            {
                Direction = direction, Url = group.Key,
                Links = group.Count(),
                PageRank = PageRankSheet.Raw(pages.GetValueOrDefault(group.Key))
            })
            .OrderByDescending(row => row.Links);
    }

    private static IEnumerable<KeywordRollup> KeywordCoverage(List<KeywordHit> hits) =>
        Rollup(hits, "Weighted score", h => h.Score)
            .Concat(Rollup(hits, "Links", h => h.AnchorHits))
            .Concat(Rollup(hits, "Headings", h => h.H1Hits + h.HeadingHits))
            .Concat(Rollup(hits, "Meta tags", h => h.TitleHits + h.MetaHits))
            .Concat(Rollup(hits, "Image alt", h => h.ImgAltHits))
            .Concat(Rollup(hits, "Content", h => h.BodyCount));

    private static IEnumerable<KeywordRollup> Rollup(IEnumerable<KeywordHit> hits, string placement, Func<KeywordHit, int> value)
    {
        return hits.Select(hit => (hit.Keyword, Value: value(hit)))
            .Where(hit => hit.Value > 0)
            .GroupBy(hit => hit.Keyword, StringComparer.Ordinal)
            .Select(group => new KeywordRollup { Placement = placement, Keyword = group.Key, Score = group.Sum(hit => hit.Value), Pages = group.Count() })
            .OrderByDescending(row => row.Score);
    }

    private static IEnumerable<KeywordTargetRow> Targeting(RunSnapshot snapshot, Dictionary<string, SnapshotPage> pages)
    {
        var hits = snapshot.KeywordHits.ToLookup(hit => hit.Keyword, StringComparer.Ordinal);
        // Older runs omit the input list. Recover unmatched terms from detector messages.
        var missing = snapshot.Issues.Where(issue => issue.Code == "keyword-without-page")
            .Select(issue => issue.Detail.Split('"'))
            .Where(parts => parts.Length >= 3)
            .Select(parts => string.Join('"', parts[1..^1]).Trim().ToLowerInvariant())
            .Where(term => term.Length > 0);
        var supplied = snapshot.Keywords.Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 0);
        return hits.Select(group => group.Key).Union(missing, StringComparer.Ordinal).Union(supplied, StringComparer.Ordinal)
            .Select(keyword =>
            {
                var group = hits[keyword];
                var best = group.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Url, StringComparer.Ordinal).FirstOrDefault();
                var target = group.Where(hit => (hit.TitleHits > 0 || hit.H1Hits > 0 || hit.UrlHits > 0) &&
                        pages.GetValueOrDefault(hit.Url) is { Indexable: true, GscOnly: false })
                    .OrderByDescending(hit => hit.Score)
                    .ThenByDescending(hit => pages[hit.Url].IndexablePageRank)
                    .ThenBy(hit => hit.Url, StringComparer.Ordinal)
                    .FirstOrDefault();
                return new KeywordTargetRow
                {
                    Keyword = keyword,
                    Status = target != null ? "Target found" : best == null ? "No matches recorded" : "No indexable target",
                    BestIndexableTarget = target?.Url,
                    IndexablePageRank = target == null ? null : PageRankSheet.Indexable(pages[target.Url]),
                    BestUrl = best?.Score > 0 ? best.Url : null,
                    Score = best?.Score,
                    CompetingPages = best == null ? null : IssueDetector.CompetingPages(group, pages).Count(),
                    TitleHits = best?.TitleHits,
                    H1Hits = best?.H1Hits,
                    UrlHits = best?.UrlHits,
                    BodyCount = best?.BodyCount,
                    AnchorHits = best?.AnchorHits
                };
            })
            .OrderByDescending(row => row.Score).ThenBy(row => row.Keyword, StringComparer.Ordinal);
    }

    private static IEnumerable<RedirectRow> RedirectRows(RunSnapshot snapshot)
    {
        foreach (var hop in snapshot.Pages.SelectMany(page => page.Redirects))
        {
            yield return new RedirectRow { From = hop.From, To = hop.To, StatusCode = hop.StatusCode, Kind = "redirect" };
        }

        foreach (var page in snapshot.Pages.Where(page => page.Canonical.Length > 0 && !page.Canonical.Equals(page.Url, StringComparison.Ordinal)))
            yield return new RedirectRow { From = page.Url, To = page.Canonical, StatusCode = page.StatusCode, Kind = "canonical" };
    }

    private sealed class LinkCountRow
    {
        public string Direction { get; set; } = "";
        public string Url { get; set; } = "";
        public int Links { get; set; }
        public double? PageRank { get; set; }
    }

    private sealed class KeywordRollup
    {
        public string Placement { get; set; } = "";
        public string Keyword { get; set; } = "";
        public int Score { get; set; }
        public int Pages { get; set; }
    }

    private sealed class KeywordTargetRow
    {
        public string Keyword { get; set; } = "";
        public string Status { get; set; } = "";
        public string? BestIndexableTarget { get; set; }
        public double? IndexablePageRank { get; set; }
        public string? BestUrl { get; set; }
        public int? Score { get; set; }
        public int? CompetingPages { get; set; }
        public int? TitleHits { get; set; }
        public int? H1Hits { get; set; }
        public int? UrlHits { get; set; }
        public int? BodyCount { get; set; }
        public int? AnchorHits { get; set; }
    }

    private sealed class UrlDetailRow
    {
        public string Url { get; set; } = "";
        public string Detail { get; set; } = "";
    }

    private sealed class PatternRow
    {
        public string Pattern { get; set; } = "";
        public int Discovered { get; set; }
        public int Crawled { get; set; }
    }

    private sealed class DuplicateRow
    {
        public string Url { get; set; } = "";
        public string OtherUrl { get; set; } = "";
        public int Distance { get; set; }
        public string Title { get; set; } = "";
    }

    private sealed class RedirectRow
    {
        public string Kind { get; set; } = "";
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        public int StatusCode { get; set; }
    }

    private static string SearchScope(string? page) => string.IsNullOrWhiteSpace(page) ? "Property" : "Page";

    private static object MetricTotal(List<SnapshotPage> pages, Func<SnapshotPage, double> metric) =>
        pages.Count > 0 && pages.All(p => PerformanceValue(p, metric(p)).HasValue)
            ? pages.Sum(metric) : "Unavailable";

    internal static double? PerformanceValue(SnapshotPage page, double value) =>
        page.HasSearchPerformanceRow == true || value != 0 ? value : null;

    private static bool HasPerformance(SnapshotPage page) =>
        page.HasSearchPerformanceRow == true || page.Impressions > 0 || page.Clicks > 0 ||
        page.Ctr > 0 || page.AvgPosition > 0;

    internal static string PerformanceStatus(SnapshotPage page) => page.HasSearchPerformanceRow == true
        ? "observed" : HasPerformance(page) ? "legacy values (unverified)" : "unmeasured";

    private sealed class PageStatRow
    {
        public string Url { get; set; } = "";
        public int StatusCode { get; set; }
        public string FinalUrl { get; set; } = "";
        public int Depth { get; set; }
        public int ClickDepth { get; set; }
        public bool Indexable { get; set; }
        public string IndexableReason { get; set; } = "";
        public string IndexableTarget { get; set; } = "";
        public bool InSitemap { get; set; }
        public bool RobotsAllowed { get; set; }
        public double? PageRank { get; set; }
        public double? IndexablePageRank { get; set; }
        public int InboundLinks { get; set; }
        public int OutboundLinks { get; set; }
        public string Title { get; set; } = "";
        public string MetaDescription { get; set; } = "";
        public string H1 { get; set; } = "";
        public string Canonical { get; set; } = "";
        public string MetaRobots { get; set; } = "";
        public string XRobotsTag { get; set; } = "";
        public int WordCount { get; set; }
        public int RawWordCount { get; set; }
        public int RenderedOnlyLinks { get; set; }
        public string JsonLdTypes { get; set; } = "";
        public double? Impressions { get; set; }
        public double? Clicks { get; set; }
        public double? Ctr { get; set; }
        public double? AvgPosition { get; set; }
        public string Performance { get; set; } = "";
        public string CoverageState { get; set; } = "";
        public string IndexVerdict { get; set; } = "";
        public string GoogleCanonical { get; set; } = "";
        public string Error { get; set; } = "";

        public static PageStatRow From(SnapshotPage page) => new()
        {
            Url = page.Url,
            StatusCode = page.StatusCode,
            FinalUrl = page.FinalUrl,
            Depth = page.Depth,
            ClickDepth = page.ClickDepth,
            Indexable = page.Indexable,
            IndexableReason = page.IndexableReason,
            IndexableTarget = page.IndexableTarget,
            InSitemap = page.InSitemap,
            RobotsAllowed = page.RobotsAllowed,
            PageRank = PageRankSheet.Raw(page),
            IndexablePageRank = PageRankSheet.Indexable(page),
            InboundLinks = page.InboundLinks,
            OutboundLinks = page.OutboundLinks,
            Title = page.Title,
            MetaDescription = page.MetaDescription,
            H1 = page.H1,
            Canonical = page.Canonical,
            MetaRobots = page.MetaRobots,
            XRobotsTag = page.XRobotsTag,
            WordCount = page.WordCount,
            RawWordCount = page.RawWordCount,
            RenderedOnlyLinks = page.RenderedOnlyLinks,
            JsonLdTypes = page.JsonLdTypes,
            Impressions = PerformanceValue(page, page.Impressions),
            Clicks = PerformanceValue(page, page.Clicks),
            Ctr = PerformanceValue(page, page.Ctr),
            AvgPosition = PerformanceValue(page, page.AvgPosition),
            Performance = PerformanceStatus(page),
            CoverageState = page.CoverageState,
            IndexVerdict = page.IndexVerdict,
            GoogleCanonical = page.GoogleCanonical,
            Error = page.Error
        };
    }

    private sealed class RawRenderedRow
    {
        public string Url { get; set; } = "";
        public string RawTitle { get; set; } = "";
        public string RenderedTitle { get; set; } = "";
        public bool TitleDiffers { get; set; }
        public string RawCanonical { get; set; } = "";
        public string RenderedCanonical { get; set; } = "";
        public bool CanonicalDiffers { get; set; }
        public string RawMetaRobots { get; set; } = "";
        public string RenderedMetaRobots { get; set; } = "";
        public bool MetaRobotsDiffers { get; set; }
        public int RawWordCount { get; set; }
        public int RenderedWordCount { get; set; }
        public int RenderedOnlyLinks { get; set; }
        public string RenderedOnlyLinkSample { get; set; } = "";

        public static RawRenderedRow From(SnapshotPage page) => new()
        {
            Url = page.Url,
            RawTitle = page.RawTitle,
            RenderedTitle = page.Title,
            TitleDiffers = page.TitleDiffers,
            RawCanonical = page.RawCanonical,
            RenderedCanonical = page.Canonical,
            CanonicalDiffers = page.CanonicalDiffers,
            RawMetaRobots = page.RawMetaRobots,
            RenderedMetaRobots = page.MetaRobots,
            MetaRobotsDiffers = page.MetaRobotsDiffers,
            RawWordCount = page.RawWordCount,
            RenderedWordCount = page.WordCount,
            RenderedOnlyLinks = page.RenderedOnlyLinks,
            RenderedOnlyLinkSample = page.RenderedOnlyLinkSample
        };
    }

    private sealed class GscPageRow
    {
        public string Url { get; set; } = "";
        public double? Clicks { get; set; }
        public double? Impressions { get; set; }
        public double? Ctr { get; set; }
        public double? AvgPosition { get; set; }
        public double? IndexablePageRank { get; set; }
        public string Performance { get; set; } = "";
        public string CoverageState { get; set; } = "";
        public string IndexVerdict { get; set; } = "";
        public string GoogleCanonical { get; set; } = "";
        public string? InspectedAt { get; set; }
        public string? LastObservedImpressionDate { get; set; }
        public string LastCrawlTime { get; set; } = "";

        public static GscPageRow From(SnapshotPage page) => new()
        {
            Url = page.Url,
            Clicks = PerformanceValue(page, page.Clicks),
            Impressions = PerformanceValue(page, page.Impressions),
            Ctr = PerformanceValue(page, page.Ctr),
            AvgPosition = PerformanceValue(page, page.AvgPosition),
            IndexablePageRank = PageRankSheet.Indexable(page),
            Performance = PerformanceStatus(page),
            CoverageState = page.CoverageState,
            IndexVerdict = page.IndexVerdict,
            GoogleCanonical = page.GoogleCanonical,
            InspectedAt = page.InspectedAt?.ToString("O"),
            LastObservedImpressionDate = page.LastObservedImpressionDate,
            LastCrawlTime = page.LastCrawlTime
        };
    }
}
