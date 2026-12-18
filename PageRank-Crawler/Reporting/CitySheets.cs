using OfficeOpenXml;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class CitySheets
{
    internal static void Write(ExcelPackage package, RunSnapshot run, IReadOnlyList<StoreSite> sites, int limit)
    {
        var plans = CityPlanner.Build(run, sites);
        var empty = sites.Count == 0 ? "No locations identified. Capture individual location pages with structured addresses."
            : "No locations assigned to a city. Check Store Coverage for exclusions and verify structured addresses.";
        var summaries = new NeighborhoodSheets.Section(limit, index => NeighborhoodSheets.Start(package, Part("Cities", index),
            plans.Count == 0 ? empty : "Cities come from structured addresses. Suggested keywords are ideas. Keep GSC property and page counts separate. See Store Coverage for exclusions.",
            "City", true, ("City", 24), ("Evidence", 20), ("Region", 18), ("Country", 16), ("Opportunity", 18),
            ("Target keywords", 31), ("Suggested keywords", 36), ("Suggested URL", 46), ("Next step", 53),
            ("Eligible locations", 18), ("Held pages", 15), ("Directory pages", 18),
            ("Property queries", 19), ("Page queries", 19),
            ("Existing", 14), ("Redirect", 14), ("Missing", 14), ("Unknown", 14),
            ("Directory title and URL", 65), ("Other local pages to check", 65)));
        var queryPages = new NeighborhoodSheets.QuerySection(package, limit, city: true);
        var source = LocalKeywords.QuerySource(run);
        var details = new NeighborhoodSheets.Section(limit, index => NeighborhoodSheets.Start(package, Part("City Locations", index),
            plans.Count == 0 ? empty : "Each directory and location pair has one row. Verify missing links on the live page. Held pages are excluded from suggestions.",
            "City", false, ("City", 24), ("Return", 17), ("Region", 18), ("Country", 16), ("Link", 16),
            ("Next step", 44), ("Directory URL", 54), ("Location URL", 54), ("Suggested anchor", 45),
            ("Saved link or hold", 52), ("Brand", 26), ("Address", 42), ("Location ID or URL", 40), ("Source", 70), ("Observed at", 32)));

        int key = 0;
        foreach (var plan in plans.OrderBy(p => NeighborhoodSheets.Priority(p.Intent)))
        {
            key++;
            var market = plan.Market;
            var (summary, row) = summaries.Next();
            int Count(string status) => plan.Links.Count(l => l.Status == status);
            static string Describe(IReadOnlyList<SnapshotPage> pages) =>
                string.Join("\n", pages.Select(d => $"{d.Title} — {d.Url}"));
            var advice = plan.Locations.Count == 0 ? "Resolve the holds before recommending links."
                : plan.Directories.Count == 0 && plan.LocalPages.Count > 0 ? "Check the possible local pages before choosing a directory for these links."
                : plan.Directories.Count == 0 ? "No clear directory match in this crawl. Check existing city and location pages before planning a guide."
                : plan.Directories.Count > 1 ? "Check which directories serve each location and review overlap before adding links."
                : "Review this directory and verify its links to eligible locations.";
            var intent = plan.Intent;
            NeighborhoodSheets.Values(summary, row, 94, market.City, null, market.Region, market.Country, intent.Opportunity,
                NeighborhoodSheets.Terms(intent.Targets), NeighborhoodSheets.Suggestions(intent.Suggestions), intent.SuggestedUrl, advice,
                plan.Locations.Count, plan.Held.Count, plan.Directories.Count, null, null, Count("Existing"), Count("Redirect"),
                Count("Missing"), Count("Unknown"), Describe(plan.Directories), Describe(plan.LocalPages));
            summary.Cells[row, 5].Style.Font.Bold = true;
            queryPages.Write(summary, row, key, market.City, $"{market.City}, {market.Region}, {market.Country}",
                intent.Queries ?? [], source);
            var first = true;
            void Destination(StoreSite site, StoreLink? link)
            {
                var (detail, evidence) = details.Next();
                if (first) NeighborhoodSheets.Link(summary, row, 2, detail, key, "See locations");
                first = false;
                var action = link?.Status switch
                {
                    "Existing" => "Check the anchor and destination.",
                    "Redirect" => "Point the link directly at the eligible location.",
                    "Missing" => "Confirm the gap, then link to this location if relevant.",
                    "Unknown" when link.From == "" => "Identify a suitable directory first.",
                    "Unknown" => "Check outgoing links on the directory.",
                    _ => "Review the hold before linking."
                };
                NeighborhoodSheets.Values(detail, evidence, 90, market.City, null, market.Region, market.Country,
                    link?.Status ?? "Hold", action, link?.From, site.Url, link?.Anchor, link?.Evidence ?? site.Reason,
                    site.Brand, site.Address, site.Id, site.Source, site.ObservedAt?.ToString("O"));
                NeighborhoodSheets.Link(detail, evidence, 2, summary, key, "See city");
            }
            var byUrl = plan.Locations.ToDictionary(s => s.Url);
            foreach (var link in plan.Links) Destination(byUrl[link.To], link);
            foreach (var held in plan.Held) Destination(held, null);
        }
        summaries.Finish();
        details.Finish();
        queryPages.Finish();
    }
}
