using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

/// <summary>Plain-language meaning and next step for each issue code, shown on the Summary sheet.</summary>
public static class IssueGuide
{
    private static readonly Dictionary<string, (string Meaning, string Action)> Entries = new(StringComparer.Ordinal)
    {
        ["robots-blocked-but-linked"] = ("Internal links point at a URL that robots.txt blocks.", "Remove the links, or allow the URL if it should rank."),
        ["error-with-inbound-links"] = ("Internal links point at a URL that returns an error.", "Fix the link, or redirect the address to the right page."),
        ["not-fetched"] = ("A linked URL could not be fetched.", "Open the URL and find out why it fails."),
        ["redirect-chain"] = ("The URL redirects more than once before it reaches a page.", "Redirect straight to the final address."),
        ["redirect-loop"] = ("The redirects lead back to a URL already visited.", "Fix the redirect rule so it ends on a page."),
        ["canonical-points-elsewhere"] = ("The page names another URL as the preferred version, so it will not be indexed itself.", "Confirm that is intended. If not, point the canonical at the page itself."),
        ["noindex-with-inbound-links"] = ("Internal links point at a page that asks not to be indexed.", "Link to an indexable page instead, or remove noindex."),
        ["rendered-only-content"] = ("Most of the text appears only after JavaScript runs.", "Put the content in the HTML the server sends."),
        ["rendered-only-links"] = ("Some links appear only after JavaScript runs.", "Put the links in the HTML the server sends."),
        ["missing-title"] = ("An indexable page has no title.", "Write a title that names the page's subject and place."),
        ["missing-h1"] = ("An indexable page has no main heading.", "Add one H1 that says what the page is about."),
        ["missing-meta-description"] = ("An indexable page has no meta description.", "Write one or two sentences that describe the page."),
        ["orphan-page"] = ("The page is in the sitemap and no internal link reaches it.", "Link to it from a relevant page, or take it out of the sitemap."),
        ["duplicate-title"] = ("Several indexable pages share the same title.", "Give each page its own title."),
        ["duplicate-h1"] = ("Several indexable pages share the same main heading.", "Give each page its own H1."),
        ["crawl-trap"] = ("One URL pattern produces a very large number of addresses.", "Block the variants or point them at one canonical URL."),
        ["near-duplicate"] = ("Two pages have almost the same text.", "Make each page distinct, or keep one of them."),
        ["keyword-cannibalization"] = ("More than one indexable page has every word of this keyword in its title or H1.", "Choose one page for the keyword and reword the others."),
        ["keyword-without-page"] = ("No indexable page has every word of this keyword in its title, H1 or URL.", "Choose or create a page for it, or drop the keyword from keywords.txt."),
        ["keyword-on-low-pagerank-page"] = ("The page that targets this keyword receives less internal link weight than most pages.", "Link to it from stronger pages."),
        ["missing-structured-data"] = ("The page lacks structured data that the configuration expects.", "Add the missing schema type."),
        ["high-pagerank-low-impressions"] = ("A heavily linked page gets almost no impressions in Google.", "Decide whether it should rank. If not, move the links to pages that should."),
        ["striking-distance"] = ("A query averages position 8 to 20, just below the top results.", "Strengthen the page that should rank for it: title, H1, copy and internal links."),
        ["indexable-not-indexed"] = ("The crawl finds the page indexable, and Google has not indexed it.", "Check the reason in Search Console, then improve the content or the links to it."),
        ["google-canonical-mismatch"] = ("Google chose a different canonical URL from the one the page declares.", "Make links, the sitemap and the canonical tag agree on one URL."),
        ["query-missing-from-keywords"] = ("Google shows the site for this query and it is not in keywords.txt.", "Add it to keywords.txt if it matters, so later crawls track it."),
        ["gsc-page-not-crawled"] = ("Google shows a URL that no link or sitemap entry on the site leads to. The detail gives its current status.", "Redirect it to the current page if it returns an error. Link to it if it is a live page.")
    };

    public static string Meaning(string code) => Entries.TryGetValue(code, out var entry) ? entry.Meaning : "";

    public static string Action(string code) => Entries.TryGetValue(code, out var entry) ? entry.Action : "";

    internal static (string Action, string Reason) Decision(string family, string subject,
        IReadOnlyList<Issue> issues, SnapshotPage? page)
    {
        var reason = Meaning(family);
        return family switch
        {
            "duplicate-title" when issues.Any(i => i.Code == "duplicate-h1") =>
                ("Do the pages serve the same purpose, or should their titles and headings distinguish them?",
                 "The same pages share both a title and a main heading."),
            "duplicate-title" => ("Do these pages serve different purposes and need distinct titles?", reason),
            "duplicate-h1" => ("Does the heading describe each page accurately?", reason),
            "orphan-page" => subject switch
            {
                "indexable" => ("Which pages belong in navigation, and where should visitors find them?", reason),
                "noindex" => ("Is exclusion intentional? Verify the sitemap and indexing directive before adding links.", reason),
                "redirect" => ("Is the destination correct, and should the sitemap point directly to it?", reason),
                _ => ("Verify indexing and sitemap intent before adding links.",
                    $"{reason} The recorded indexing reason is {(string.IsNullOrWhiteSpace(page?.IndexableReason) ? "unknown" : page.IndexableReason)}.")
            },
            "missing-h1" => ("Should the visible page heading be marked up as an H1?", reason),
            "missing-meta-description" => ("Would a tailored search snippet help visitors choose these pages?", reason),
            "high-pagerank-low-impressions" when page?.HasSearchPerformanceRow != true =>
                ("Check Search Console coverage before assessing this page.",
                    "A verified performance row is unavailable. Impression count is unknown."),
            "near-duplicate" => ("Do these pages serve distinct searches or should they be consolidated?", reason),
            "keyword-without-page" => ("Should these terms be tracked for this site?", reason),
            "query-missing-from-keywords" => ("Which search queries should be added to the keyword list?", reason),
            _ when reason.Length == 0 => ("Verify the recorded observation before making changes.", family),
            _ => (Action(family), reason)
        };
    }
}
