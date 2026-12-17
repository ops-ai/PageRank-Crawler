using OfficeOpenXml;
using OfficeOpenXml.Table;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

public static class ExcelReport
{
    private static int _licenseSet;

    public static void Write(RunSnapshot snapshot, string path) => WriteCopies(snapshot, [path]);

    internal static void WriteCopies(RunSnapshot snapshot, IReadOnlyList<string> paths)
    {
        if (paths.Count is < 1 or > 2)
            throw new ArgumentException("Specify one or two report paths.", nameof(paths));

        var destinations = paths.Select(Path.GetFullPath).ToArray();
        var staged = destinations.Select(path =>
            Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.xlsx")).ToArray();
        try
        {
            Render(snapshot, staged[0]);
            using (var check = new ExcelPackage(new FileInfo(staged[0])))
            {
                if (check.Workbook.Worksheets.Count == 0)
                    throw new InvalidDataException("Rendered workbook has no worksheets.");
            }

            if (paths.Count == 1)
            {
                File.Move(staged[0], destinations[0], overwrite: true);
                return;
            }

            File.Copy(staged[0], staged[1]);
            PublishPair(staged, destinations);
        }
        finally
        {
            foreach (var path in staged) File.Delete(path);
        }
    }

    private static void PublishPair(string[] staged, string[] destinations)
    {
        // Keep the old first report until both sibling renames succeed.
        var backup = staged[0] + ".bak";
        var existing = File.Exists(destinations[0]);
        if (existing) File.Replace(staged[0], destinations[0], backup);
        else File.Move(staged[0], destinations[0]);

        try
        {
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

    private static void Render(RunSnapshot snapshot, string path)
    {
        EnsureLicense();
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var package = new ExcelPackage(stream);
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);

        ActionSheets.Write(package, FindingPriority.Rank(snapshot, FindingBuilder.Build(snapshot)));
        var summary = package.Workbook.Worksheets.Add(WorkbookNavigation.Summary);
        if (snapshot.Visibility is { } visibility)
        {
            var counts = visibility.Findings.ToLookup(f => f.Check);
            Add(package, "Visibility Checks", Visibility.VisibilityReport.Catalog.Select(c => new
            {
                c.Id, c.Name, c.Surface, c.Baseline, c.PriorEvidence,
                Results = counts[c.Id].Count(), c.Citation, c.Limit
            }));
            Add(package, "Visibility Findings", visibility.Findings.Take(50000));
        }
        if (snapshot.OptionalImports is { } imports)
        {
            Add(package, "Phase 3 Fields", Imports.ImportReport.Fields(imports));
            if (imports.CruxFile != null)
            {
                Add(package, "CrUX Observations", imports.Crux.Take(10000));
                if (imports.Crux.Count > 0)
                {
                    var sheet = package.Workbook.Worksheets["CrUX Observations"];
                    sheet.Cells[2, 5, sheet.Dimension.End.Row, 6].Style.Numberformat.Format = "yyyy-mm-dd";
                    sheet.Column(5).Width = sheet.Column(6).Width = 14;
                }
            }
            if (imports.RdapFile != null)
                Add(package, "Registry Events", imports.Registrations.Select(r => new
                {
                    r.Domain, r.RegistryUrl, RetrievedAt = r.RetrievedAt.ToString("O"), r.EventAction,
                    EventDate = r.EventDate?.ToString("O"), r.RegistryAgeDays, r.LastCreationDaysSince1995, r.Coverage
                }));
            if (imports.MerchantFile != null) Add(package, "Merchant Offers", imports.Offers.Take(10000));
        }
        if (snapshot.PhaseTwoVersion != null)
        {
            Add(package, "Phase 2 Fields", Evidence.PhaseTwoReport.Fields(snapshot));
            Add(package, "Phase 2 Samples", Evidence.PhaseTwoReport.Samples(snapshot));
            var fields = package.Workbook.Worksheets["Phase 2 Fields"];
            fields.View.FreezePanes(2, 2);
            fields.Column(6).Width = 70;
            fields.Column(6).Style.WrapText = true;
            fields.Column(7).Width = 55;
            fields.Column(7).Style.WrapText = true;
        }
        if (snapshot.EvidenceVersion != null)
        {
            Add(package, "Mapping Index", MappingCatalog.Rows);
            var index = package.Workbook.Worksheets["Mapping Index"];
            index.View.FreezePanes(2, 2);
            var widths = new double[] { 60, 13, 44, 58, 65, 50, 32, 25, 32 };
            for (var column = 0; column < widths.Length; column++)
            {
                index.Column(column + 1).Width = widths[column];
                index.Column(column + 1).Style.WrapText = true;
            }
            Add(package, "Crawl Evidence", snapshot.Pages.Where(p => p.Diagnostics != null).Select(p => new
            {
                p.Url, p.Diagnostics!.Template, p.Diagnostics.Representation, p.Diagnostics.RegistrableDomain,
                FetchStatus = p.Http?.Status, BodyBytes = p.Http?.DecodedBytesRead, BodyTruncated = p.Http?.BodyTruncated,
                AddedTokens = p.Document?.NewRenderedTokens, SampleLimitReached = SiteDiagnostics.Effective(p.Document)?.SampleLimitReached,
                Findings = string.Join(", ", p.Diagnostics.Findings)
            }));
            Add(package, "Template Findings", snapshot.Pages.Where(p => p.Diagnostics != null)
                .SelectMany(p => p.Diagnostics!.Findings.Select(f => (p.Url, p.Diagnostics.Template, Finding:f)))
                .GroupBy(r => (r.Template, r.Finding)).Select(g => new {
                    g.Key.Template, g.Key.Finding, UrlCount = g.Count(), ExampleUrl = g.First().Url,
                    SuggestedEdit = g.Key.Finding.Contains("title") ? "Review the page title and its template." : "Review the meta description and its template."
                }));
        }
        Add(package, "Issues", snapshot.Issues.Select(issue => new IssueRow { Code = issue.Code, Url = issue.Url, Detail = issue.Detail, Priority = issue.Priority }));
        Add(package, "Page Stats", snapshot.Pages.Select(PageStatRow.From));
        Add(package, "Inbound Links", CountLinks(snapshot.Links.Where(link => !link.External), link => link.To, pages));
        Add(package, "Outbound Links", CountLinks(snapshot.Links, link => link.From, pages));
        Add(package, "Keywords Used", Rollup(snapshot.KeywordHits, hit => hit.Score));
        Add(package, "Keyword Targeting", Targeting(snapshot));
        Add(package, "Keywords in links", Rollup(snapshot.KeywordHits, hit => hit.AnchorHits));
        Add(package, "Keywords in headings", Rollup(snapshot.KeywordHits, hit => hit.H1Hits + hit.HeadingHits));
        Add(package, "Keywords in meta tags", Rollup(snapshot.KeywordHits, hit => hit.TitleHits + hit.MetaHits));
        Add(package, "Keywords in img alt", Rollup(snapshot.KeywordHits, hit => hit.ImgAltHits));
        Add(package, "Keywords in content", Rollup(snapshot.KeywordHits, hit => hit.BodyCount));
        Add(package, "Raw vs Rendered", snapshot.Pages.Where(page => page.TitleDiffers || page.CanonicalDiffers || page.MetaRobotsDiffers || page.RenderedOnlyLinks > 0 || page.WordCount != page.RawWordCount).Select(RawRenderedRow.From));
        Add(package, "Robots Blocked", snapshot.Pages.Where(page => !page.RobotsAllowed).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.InSitemap ? "In sitemap" : "Discovered from a link" }));
        Add(package, "Redirects and Canonicals", RedirectRows(snapshot));
        Add(package, "Orphans", snapshot.Pages.Where(page => page.InSitemap && page.InboundLinks == 0 && !page.Url.Equals(snapshot.StartUrl, StringComparison.Ordinal)).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.IndexableReason }));
        Add(package, "Crawl Traps", snapshot.Patterns.Where(pattern => pattern.Discovered > 1).Select(pattern => new PatternRow { Pattern = pattern.Pattern, Discovered = pattern.Discovered, Crawled = pattern.Crawled }));
        Add(package, "Near Duplicates", snapshot.Duplicates.Select(duplicate => new DuplicateRow { Url = duplicate.Url, OtherUrl = duplicate.OtherUrl, Distance = duplicate.Distance, Title = duplicate.Title }));
        Add(package, "Structured Data", snapshot.Pages.Where(page => page.JsonLdTypes.Length > 0 || snapshot.Issues.Any(issue => issue.Code == "missing-structured-data" && issue.Url == page.Url)).Select(page => new UrlDetailRow { Url = page.Url, Detail = page.JsonLdTypes.Length == 0 ? "Missing expected type" : page.JsonLdTypes }));
        Add(package, "Link Suggestions", snapshot.Suggestions.Select(suggestion => new SuggestionRow { FromUrl = suggestion.FromUrl, ToUrl = suggestion.ToUrl, Keyword = suggestion.Keyword, Reason = suggestion.Reason }));

        if (snapshot.GscImported)
        {
            Add(package, "GSC Breakdown Sample", snapshot.SearchBreakdowns.Take(10000));
            Add(package, "Query Coverage Sample", snapshot.QueryCoverage.Take(10000).Select(q => new
            {
                q.Page, q.Query, q.Impressions, q.DistinctQueryTerms, q.TitleFraction, q.DescriptionFraction, q.CombinedFraction,
                TitleTerms = string.Join(" ", q.MatchedTitleTerms), DescriptionTerms = string.Join(" ", q.MatchedDescriptionTerms),
                UrlTerms = string.Join(" ", q.MatchedUrlTerms), q.KeywordMatcherTitleMatch
            }));
            Add(package, "Title Match", snapshot.TitleMatch);
            Add(package, "GSC Pages", snapshot.Pages.Where(page => page.Impressions > 0 || page.Clicks > 0 || page.CoverageState.Length > 0).Select(GscPageRow.From));
            Add(package, "GSC Queries", snapshot.Queries.Select(query => new GscQuerySheetRow { Query = query.Query, Page = query.Page, Clicks = query.Clicks, Impressions = query.Impressions, Ctr = query.Ctr, Position = query.Position }));
            Add(package, "Opportunities", snapshot.Issues.Where(issue => issue.Code is "high-pagerank-low-impressions" or "striking-distance" or "indexable-not-indexed" or "google-canonical-mismatch" or "query-missing-from-keywords" or "gsc-page-not-crawled").Select(issue => new IssueRow { Code = issue.Code, Url = issue.Url, Detail = issue.Detail, Priority = issue.Priority }));
        }

        AddSummary(package, summary, snapshot);
        package.Save();
    }

    public static void WriteDiff(DiffResult diff, string path)
    {
        EnsureLicense();
        using var stream = new FileStream(path, FileMode.Create);
        using var package = new ExcelPackage(stream);
        Add(package, "Pages Added", diff.Added);
        Add(package, "Pages Removed", diff.Removed);
        Add(package, "Changed", diff.Changed);
        Add(package, "PageRank Movers", diff.Movers);
        Add(package, "Issues Opened", diff.Opened.Select(issue => new IssueRow { Code = issue.Code, Url = issue.Url, Detail = issue.Detail, Priority = issue.Priority }));
        Add(package, "Issues Closed", diff.Closed.Select(issue => new IssueRow { Code = issue.Code, Url = issue.Url, Detail = issue.Detail, Priority = issue.Priority }));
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

    private static void EnsureLicense()
    {
        if (Interlocked.Exchange(ref _licenseSet, 1) == 0)
            ExcelPackage.License.SetNonCommercialOrganization("PageRank-Crawler");
    }

    private static void AddSummary(ExcelPackage package, ExcelWorksheet sheet, RunSnapshot snapshot)
    {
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
        var row = WorkbookNavigation.Contents(sheet, package.Workbook.Worksheets);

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
            sheet.Row(row).Height = 32;
            row++;
        }

        var crawled = snapshot.Pages.Where(page => !page.GscOnly).ToList();
        var fetched = crawled.Where(page => page.StatusCode > 0).ToList();
        Heading("Crawl");
        if (snapshot.EvidenceVersion != null)
        {
            Line("Evidence catalog", snapshot.EvidenceVersion);
            Line("Pages with captured documents", crawled.Count(p => p.Document != null));
            Line("Pages with a capped document sample", crawled.Count(p => SiteDiagnostics.Effective(p.Document)?.SampleLimitReached == true));
            if (snapshot.Limits is { } limits)
                Line("Configured crawl limits", $"{limits.MaxPages} URLs, depth {limits.MaxDepth}, {limits.MaxPerPattern} per URL pattern, {limits.PerDocumentSample} per DOM collection");
            Note("Mapping Index gives the snapshot path for each field. Missing observations are unavailable.");
        }
        if (snapshot.GscImported)
            Line("Breakdown / query coverage rows (first 10,000 of each in workbook)", $"{snapshot.SearchBreakdowns.Count} / {snapshot.QueryCoverage.Count}");
        Line("Crawled", snapshot.CrawledAt.ToString("yyyy-MM-dd HH:mm"));
        Line("Start URL", snapshot.StartUrl);
        Line("URLs fetched", fetched.Count);
        Line("Returned a page (200)", fetched.Count(page => page.StatusCode == 200));
        Line("Indexable pages", crawled.Count(page => page.Indexable));
        Line("Marked noindex", crawled.Count(page => page.IndexableReason == "noindex"));
        Line("Canonical points to another URL", crawled.Count(page => page.IndexableReason == "canonicalized"));
        Line("Redirects", fetched.Count(page => page.StatusCode is >= 300 and < 400));
        Line("Errors (4xx and 5xx)", fetched.Count(page => page.StatusCode >= 400));
        Line("Blocked by robots.txt", crawled.Count(page => !page.RobotsAllowed));
        Line("URLs in the sitemap", crawled.Count(page => page.InSitemap));
        Line("Indexable pages missing from the sitemap", crawled.Count(page => page.Indexable && !page.InSitemap));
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
                Line("Source", gsc.Source);
                if (gsc.StartDate.Length > 0)
                    Line("Period", $"{gsc.StartDate} to {gsc.EndDate}");
                if (gsc.PropertyTotalsObserved == true || gsc.Impressions > 0)
                {
                    Line("Clicks, whole property", gsc.Clicks);
                    Line("Impressions, whole property", gsc.Impressions);
                }
            }

            var joined = snapshot.Pages.Where(page => page.Impressions > 0 || page.Clicks > 0).ToList();
            Line($"URLs on {snapshot.Host} with impressions", joined.Count);
            Line("Clicks on those URLs", joined.Sum(page => page.Clicks));
            Line("Query rows", snapshot.Queries.Count);
            var unreached = snapshot.Pages.Where(page => page.GscOnly).ToList();
            if (unreached.Count > 0)
            {
                var gone = unreached.Where(page => page.StatusCode >= 400).ToList();
                Line("URLs Google shows that the crawl did not reach", unreached.Count);
                Line("Of those, now returning an error", gone.Count);
                Line("Clicks on the URLs returning an error", gone.Sum(page => page.Clicks));
            }

            if (gsc != null)
            {
                foreach (var host in gsc.OtherHosts)
                    Line($"Left out: {host.Host}", $"{host.Urls} URLs, {host.Clicks:#,0} clicks");
                if (gsc.OtherHosts.Count > 0)
                    Note("The crawl covered one host, so URLs that Search Console reports on other hosts are not in this workbook.");
                if (!gsc.QueriesHavePages)
                    Note("This source lists queries without the page that ranked, so query rows have no URL.");
                if (!gsc.HasInspections)
                    Note("This source has no URL inspection data, so indexable-not-indexed and google-canonical-mismatch are not checked.");
            }
        }

        row++;
        Heading("Issues by type");
        Note("The Issues sheet lists every row, ordered by internal link weight and impressions. Opportunities repeats the Search Console rows on their own.");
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
            sheet.Cells[row, 3].Value = IssueGuide.Meaning(group.Key);
            sheet.Cells[row, 4].Value = IssueGuide.Action(group.Key);
            row++;
        }

        if (snapshot.Issues.Count == 0)
            Note("None");

        sheet.Cells[1, 1, row, 4].Style.VerticalAlignment = OfficeOpenXml.Style.ExcelVerticalAlignment.Top;
    }

    private static void Add<T>(ExcelPackage package, string name, IEnumerable<T> rows)
    {
        var sheet = package.Workbook.Worksheets.Add(name);
        var list = rows.ToList();
        if (list.Count == 0)
        {
            sheet.Cells["A1"].Value = "None";
            return;
        }

        sheet.Cells["A1"].LoadFromCollection(list, true, TableStyles.Medium4);
        try
        {
            sheet.Cells[sheet.Dimension.Address].AutoFitColumns();
        }
        catch (Exception)
        {
            // AutoFit needs libgdiplus on macOS.
        }
    }

    private static IEnumerable<LinkCountRow> CountLinks(IEnumerable<SnapshotLink> links, Func<SnapshotLink, string> key, Dictionary<string, SnapshotPage> pages)
    {
        return links.GroupBy(key, StringComparer.Ordinal)
            .Select(group => new LinkCountRow
            {
                Url = group.Key,
                Links = group.Count(),
                PageRank = pages.TryGetValue(group.Key, out var page) ? page.PageRank : 0
            })
            .OrderByDescending(row => row.Links);
    }

    private static IEnumerable<KeywordRollup> Rollup(IEnumerable<KeywordHit> hits, Func<KeywordHit, int> value)
    {
        return hits.Select(hit => (hit.Keyword, Value: value(hit)))
            .Where(hit => hit.Value > 0)
            .GroupBy(hit => hit.Keyword, StringComparer.Ordinal)
            .Select(group => new KeywordRollup { Keyword = group.Key, Score = group.Sum(hit => hit.Value), Pages = group.Count() })
            .OrderByDescending(row => row.Score);
    }

    private static IEnumerable<KeywordTargetRow> Targeting(RunSnapshot snapshot)
    {
        var pages = snapshot.Pages.ToDictionary(page => page.Url, StringComparer.Ordinal);
        return snapshot.KeywordHits.GroupBy(hit => hit.Keyword, StringComparer.Ordinal)
            .Select(group =>
            {
                var best = group.OrderByDescending(hit => hit.Score).First();
                pages.TryGetValue(best.Url, out var page);
                return new KeywordTargetRow
                {
                    Keyword = group.Key,
                    BestUrl = best.Score > 0 ? best.Url : "",
                    Score = best.Score,
                    CompetingPages = group.Count(hit => hit.TitleHits > 0 || hit.H1Hits > 0),
                    IndexablePageRank = page?.IndexablePageRank ?? 0,
                    TitleHits = best.TitleHits,
                    H1Hits = best.H1Hits,
                    UrlHits = best.UrlHits,
                    BodyCount = best.BodyCount,
                    AnchorHits = best.AnchorHits
                };
            })
            .OrderByDescending(row => row.Score);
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

    private sealed class IssueRow
    {
        public string Code { get; set; } = "";
        public string Url { get; set; } = "";
        public string Detail { get; set; } = "";
        public double Priority { get; set; }
    }

    private sealed class LinkCountRow
    {
        public string Url { get; set; } = "";
        public int Links { get; set; }
        public double PageRank { get; set; }
    }

    private sealed class KeywordRollup
    {
        public string Keyword { get; set; } = "";
        public int Score { get; set; }
        public int Pages { get; set; }
    }

    private sealed class KeywordTargetRow
    {
        public string Keyword { get; set; } = "";
        public string BestUrl { get; set; } = "";
        public int Score { get; set; }
        public int CompetingPages { get; set; }
        public double IndexablePageRank { get; set; }
        public int TitleHits { get; set; }
        public int H1Hits { get; set; }
        public int UrlHits { get; set; }
        public int BodyCount { get; set; }
        public int AnchorHits { get; set; }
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

    private sealed class SuggestionRow
    {
        public string FromUrl { get; set; } = "";
        public string ToUrl { get; set; } = "";
        public string Keyword { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    private sealed class RedirectRow
    {
        public string Kind { get; set; } = "";
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        public int StatusCode { get; set; }
    }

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
        public double PageRank { get; set; }
        public double IndexablePageRank { get; set; }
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
        public double Impressions { get; set; }
        public double Clicks { get; set; }
        public double Ctr { get; set; }
        public double AvgPosition { get; set; }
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
            PageRank = page.PageRank,
            IndexablePageRank = page.IndexablePageRank,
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
            Impressions = page.Impressions,
            Clicks = page.Clicks,
            Ctr = page.Ctr,
            AvgPosition = page.AvgPosition,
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
        public double Clicks { get; set; }
        public double Impressions { get; set; }
        public double Ctr { get; set; }
        public double AvgPosition { get; set; }
        public double IndexablePageRank { get; set; }
        public string CoverageState { get; set; } = "";
        public string IndexVerdict { get; set; } = "";
        public string GoogleCanonical { get; set; } = "";
        public string LastCrawlTime { get; set; } = "";

        public static GscPageRow From(SnapshotPage page) => new()
        {
            Url = page.Url,
            Clicks = page.Clicks,
            Impressions = page.Impressions,
            Ctr = page.Ctr,
            AvgPosition = page.AvgPosition,
            IndexablePageRank = page.IndexablePageRank,
            CoverageState = page.CoverageState,
            IndexVerdict = page.IndexVerdict,
            GoogleCanonical = page.GoogleCanonical,
            LastCrawlTime = page.LastCrawlTime
        };
    }

    private sealed class GscQuerySheetRow
    {
        public string Query { get; set; } = "";
        public string Page { get; set; } = "";
        public double Clicks { get; set; }
        public double Impressions { get; set; }
        public double Ctr { get; set; }
        public double Position { get; set; }
    }
}
