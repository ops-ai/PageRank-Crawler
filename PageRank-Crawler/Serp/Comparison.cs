using System.Text.RegularExpressions;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Serp;

internal sealed record Facts(string Title, string H1, string[] Types, int InternalLinks, int Words,
    string[] BodyTerms, string Price, string Hours, string Directions)
{
    internal static Facts Extract(ExtractedPage page, Uri uri, Plan plan)
    {
        string Match(string pattern) => Regex.Match(page.VisibleText, pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking).Value;
        var links = page.Links.Select(l => PublicWeb.Clean(l.Href))
            .OfType<string>().Where(u => new Uri(u).IdnHost == uri.IdnHost && u != uri.AbsoluteUri).Distinct().Count();
        var terms = plan.Locations.SelectMany(m => m.LocalTerms).Distinct()
            .Where(t => Mentions(page.VisibleText, t)).ToArray();
        return new(page.Title, page.H1, page.JsonLdTypes.ToArray(), links, PageExtractor.CountWords(page.VisibleText),
            terms, Match(@"\$\s*\d+(?:\.\d\d)?|\b(?:prices?|pricing)\b"),
            Match(@"\b(?:opening hours|business hours|hours|open daily|open 24|[0-9]{1,2}(?::\d\d)?\s*[ap]\.?m)\b"),
            Match(@"\b(?:directions|navigate to|get here|how to find us)\b"));
    }

    private static bool Mentions(string text, string term) => Regex.IsMatch(text,
        @"(?:^|\W)" + Regex.Escape(term) + @"(?:$|\W)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal Dictionary<string, string> Signals(Market market) => new()
    {
        ["Local title"] = string.Join(", ", market.LocalTerms.Where(t => Mentions(Title, t))),
        ["Local H1"] = string.Join(", ", market.LocalTerms.Where(t => Mentions(H1, t))),
        ["Local body"] = string.Join(", ", market.LocalTerms.Intersect(BodyTerms)),
        ["Price cue"] = Price, ["Hours cue"] = Hours, ["Directions cue"] = Directions,
        ["JSON-LD types"] = string.Join(", ", Types),
        ["Same-host destinations"] = InternalLinks == 0 ? "" : InternalLinks.ToString()
    };
}

internal static class Comparison
{
    internal static string Site(string url)
    {
        var host = new Uri(url).IdnHost;
        return DomainNames.Registrable(host) ?? host;
    }

    private static bool Owned(Plan plan, string url) =>
        plan.Locations.Any(m => Site(m.Target) == Site(url)) ||
        (plan.OwnDomains ?? []).Any(d => Site("https://" + d) == Site(url));

    internal static string? Excluded(Plan plan, string url)
    {
        var uri = new Uri(url);
        var site = Site(url);
        if (site is "yelp.com" or "yellowpages.com" or "tripadvisor.com" or "mapquest.com" or "bbb.org" or "foursquare.com" ||
            (plan.Directories ?? []).Any(d => Site("https://" + d) == site))
            return "Directory";
        if (site is "facebook.com" or "instagram.com" or "youtube.com" or "reddit.com" or "tiktok.com" or "google.com")
            return "Platform";
        if (Regex.IsMatch(uri.AbsolutePath, @"/(blog|news|articles?|guides?)(/|$)", RegexOptions.IgnoreCase))
            return "Article";
        if (Regex.IsMatch(uri.AbsolutePath, @"/(login|logout|signout|checkout|admin|account|cart|api|wp-admin|robots\.txt)(/|$)|\.(pdf|xml|zip|jpg|png|mp4)$",
            RegexOptions.IgnoreCase)) return "Outside scope";
        return null;
    }

    internal static IEnumerable<string> Candidates(OrganicRun run)
    {
        var targets = run.Plan.Locations.Where(m => run.Searches.Any(s => s.Location == m.Location && s.Status == "Success"))
            .Select(m => m.Target);
        var competitors = run.Searches.SelectMany(s => s.Results).Select(r => r.Url).OfType<string>()
            .Where(url => !Owned(run.Plan, url) && Excluded(run.Plan, url) == null);
        return targets.Concat(competitors).Distinct(StringComparer.Ordinal);
    }

    internal static string Kind(Plan plan, string? url, Landing? page)
    {
        if (url == null) return "URL withheld";
        if (Owned(plan, url)) return "Other owned";
        if (Excluded(plan, url) is { } excluded) return excluded;
        if (page?.Facts is not { } facts) return "Unknown";
        var types = facts.Types.Select(t => t.Split('/').Last()).ToArray();
        if (types.Any(t => t is "Article" or "BlogPosting" or "NewsArticle")) return "Article";
        if (types.Any(t => t is "ItemList" or "CollectionPage")) return "Listing";
        if (types.Any(t => t is "LocalBusiness" or "Store" || (plan.StoreTypes ?? []).Contains(t)) ||
            Regex.IsMatch(new Uri(page.Final).AbsolutePath, @"/(locations?|stores?|branches)/[^/]+", RegexOptions.IgnoreCase))
            return "Likely store";
        return "Unknown";
    }

    internal static readonly Dictionary<string, string> Actions = new()
    {
        ["Local title"] = "Check whether the title identifies the right market.",
        ["Local H1"] = "Verify the heading names the branch customers searched for.",
        ["Local body"] = "Check the address and add useful nearby landmarks if missing.",
        ["Price cue"] = "Check current prices and make local offers easy to find.",
        ["Hours cue"] = "Verify regular and holiday hours for this branch.",
        ["Directions cue"] = "Check route links and entrance instructions on mobile.",
        ["JSON-LD types"] = "Inspect rendered structured data and validate accurate business details.",
        ["Same-host destinations"] = "Verify useful links to services and local information."
    };
}
