using System.Text.RegularExpressions;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Reporting;

public sealed record RepairCandidate(string Url, string Label, string Reason, string Verification);

public sealed class RepairAdvisor
{
    private sealed record Address(string Brand, string City, string Number, string Street)
    {
        public (string Brand, string City, string Street) Route => (Brand, City, Street);
    }
    private sealed record Profile(string Url, string Store, string Id, bool Identified, string? Warning);
    private sealed record Destination(SnapshotPage Page, Address? Address, bool Privacy);

    private readonly string host;
    private readonly ILookup<string, Profile> profiles;
    private readonly ILookup<string, string> warningsByUrl;
    private readonly ILookup<string, SnapshotLink> links;
    private readonly ILookup<(string, string, string), Destination> byStreet;
    private readonly ILookup<string, Destination> byStore;
    private readonly Destination[] policies;
    private readonly Dictionary<string, StoreSite> sites;
    private readonly SnapshotEvidence evidence;

    internal RepairAdvisor(RunSnapshot run, IReadOnlyList<StoreSite> sites)
    {
        this.sites = sites.ToDictionary(s => s.Url, StringComparer.Ordinal);
        evidence = SnapshotEvidence.For(run);
        host = Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var start) ? start.Host : run.Host;
        var observations = (run.Visibility?.Findings ?? []).Select(ReadProfile).OfType<Profile>().ToArray();
        profiles = observations.Where(p => p.Identified).ToLookup(p => p.Url, StringComparer.Ordinal);
        warningsByUrl = observations.Where(p => p.Warning != null)
            .ToLookup(p => p.Url, p => p.Warning!, StringComparer.Ordinal);
        links = run.Links.Where(l => !l.External && !l.Nofollow && Internal(l.From))
            .ToLookup(l => l.To, StringComparer.Ordinal);
        var destinations = run.Pages.Where(p => p.StatusCode == 200 && !p.GscOnly && Internal(p.Url)
                && p.Redirects.Count == 0 && (p.FinalUrl.Length == 0 || p.FinalUrl == p.Url)
                && p.IndexableReason != "redirect"
                && (string.IsNullOrEmpty(evidence.Document(p)?.BrowserUrl) || evidence.Document(p)!.BrowserUrl == p.Url))
            .Select(p => new Destination(p, Parse(p.Url), PrivacyPage(p.Url)))
            .ToArray();
        byStreet = destinations.Where(d => d.Address != null).ToLookup(d => d.Address!.Route);
        byStore = destinations.SelectMany(d => profiles[d.Page.Url].Select(p => (p.Store, Destination: d)))
            .ToLookup(pair => pair.Store, pair => pair.Destination, StringComparer.Ordinal);
        policies = destinations.Where(d => d.Privacy).ToArray();
    }

    public static IReadOnlyList<RepairCandidate> Suggest(RunSnapshot run, Finding finding) =>
        new RepairAdvisor(run, StoreCoverage.Build(run, new())).Suggest(finding);

    internal IReadOnlyList<RepairCandidate> Suggest(Finding finding)
    {
        var target = finding.Subject;
        if (finding.List != WorkList.Fix || finding.Family != "error-with-inbound-links" || !Internal(target))
            return [];
        var address = Parse(target);
        var policy = PrivacyPage(target);
        var original = profiles[target].ToArray();
        var result = new List<RepairCandidate>();
        var options = original.SelectMany(p => byStore[p.Store])
            .Concat(address == null ? [] : byStreet[address.Route])
            .Concat(policy ? policies : []);
        foreach (var candidate in options.DistinctBy(d => d.Page.Url).OrderBy(d => d.Page.Url, StringComparer.Ordinal))
        {
            var url = candidate.Page.Url;
            if (url == target) continue;
            if (policy && candidate.Privacy)
            {
                result.Add(new(url, "Verify policy", "HTTP 200. The path also names a privacy policy or notice.",
                    "Ask the content owner which privacy policy applies."));
                continue;
            }

            var current = profiles[url].ToArray();
            var identities = original.Concat(current).Select(p => (p.Store, p.Id)).Distinct().Count();
            bool sameId = original.Length > 0 && current.Length > 0 && identities == 1;
            var records = new[] { sites.GetValueOrDefault(target), sites.GetValueOrDefault(url) }.OfType<StoreSite>();
            var conflictingIds = records.Select(site => site.LocationId).OfType<string>()
                .Concat(original.Concat(current).Select(p => p.Store)).Distinct().Count() > 1;
            var warnings = warningsByUrl[target].Concat(warningsByUrl[url])
                .Concat(records.SelectMany(site => site.StatusHolds))
                .Concat(StoreCoverage.PageStatus(candidate.Page, evidence));
            result.Add(Qualify(candidate, address, sameId, identities > 1 || conflictingIds,
                records.SelectMany(site => site.IdentityHolds), warnings));
        }
        return result;
    }

    private RepairCandidate Qualify(Destination destination, Address? failed, bool sameId,
        bool identityConflict, IEnumerable<string> siteConflicts, IEnumerable<string> statusWarnings)
    {
        var page = destination.Page;
        var actual = destination.Address;
        var facts = new List<string>();
        var conflicts = siteConflicts.Distinct().ToList();
        if (identityConflict) conflicts.Add("Store identity conflicts across the saved records.");
        if (sameId) facts.Add("Store and profile IDs agree.");
        if (failed != null && actual != null)
        {
            if (failed.Number != actual.Number)
                conflicts.Add($"Street numbers differ ({failed.Number} on the failed path and {actual.Number} on this page).");
            if (failed.Route != actual.Route)
                conflicts.Add("The brand, city or street differs between paths.");
            else facts.Add("Brand, city and street agree in the paths.");
        }

        var reference = failed ?? actual;
        var supported = false;
        if (reference != null)
        {
            var street = $"{reference.Number} {reference.Street}";
            foreach (var (line, city) in Addresses(page).Distinct())
            {
                if (Normalize(line) == street && (city.Length == 0 || Normalize(city) == reference.City))
                {
                    supported = true;
                    facts.Add($"The structured address agrees ({line} {city}).");
                }
                else conflicts.Add($"Check the structured address ({line} {city}).");
            }
            foreach (var link in links[page.Url].Where(IsDirectoryLink).DistinctBy(l => l.AnchorText))
            {
                var anchor = Normalize(link.AnchorText);
                if (anchor == street)
                {
                    supported = true;
                    facts.Add($"The directory link reads “{link.AnchorText}” on {link.From}.");
                }
                else if (anchor.Split(' ', 2) is [var number, var name] && number.All(char.IsAsciiDigit)
                    && name == reference.Street)
                    conflicts.Add($"The link on {link.From} says “{link.AnchorText}”.");
            }
        }
        var warnings = statusWarnings.Distinct().ToList();
        var reason = string.Join(" ", conflicts.Concat(warnings).Append("HTTP 200.").Concat(facts));
        if (conflicts.Count > 0)
            return new(page.Url, "Verify address", reason, "Confirm store identity, address and opening status before editing.");
        if (warnings.Count > 0)
            return new(page.Url, "Verify status", reason, "Confirm opening status with the store before editing.");
        if (sameId || supported)
            return new(page.Url, "Strong match", reason, "Confirm the store and test the link before publishing.");
        return new(page.Url, "Verify address", reason, "Verify the address independently before editing.");
    }

    // Only the parent listing in a store directory can corroborate a matching slug.
    private static bool IsDirectoryLink(SnapshotLink link)
    {
        var source = new Uri(link.From);
        var parent = source.AbsolutePath.TrimEnd('/');
        var destination = new Uri(link.To).AbsolutePath.TrimEnd('/');
        return source.Query.Length == 0 && destination.Length > 0
            && parent == destination[..destination.LastIndexOf('/')]
            && parent.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                is "locations" or "stores" or "branches";
    }

    private IEnumerable<(string Street, string City)> Addresses(SnapshotPage page)
    {
        var document = evidence.Document(page);
        var records = evidence.Study(page).Concat(document?.Rendered?.Study ?? [])
            .Concat(document?.Raw?.Study ?? []);
        foreach (var row in records.Where(r => r.Kind is "address" or "schema.PostalAddress"))
        {
            var street = row.Values.GetValueOrDefault("street") ?? row.Values.GetValueOrDefault("streetAddress");
            var city = row.Values.GetValueOrDefault("locality") ?? row.Values.GetValueOrDefault("addressLocality");
            if (!string.IsNullOrWhiteSpace(street)) yield return (street, city ?? "");
        }
    }

    // StoreChecks emits check 2 from the dated join of a roster store and profile.
    // A missing-input row can still carry an explicit adverse profile status.
    private static Profile? ReadProfile(VisibilityFinding row)
    {
        if (row.Check is not (2 or 3) || row.ObservedAt == default || string.IsNullOrWhiteSpace(row.Source)
            || row.Subject.Split(" | ") is not [var store, var id, var url]
            || string.IsNullOrWhiteSpace(store) || string.IsNullOrWhiteSpace(id) || id == "profile unassigned"
            || !row.Evidence.StartsWith("Profile status ", StringComparison.OrdinalIgnoreCase)) return null;
        var fields = row.Evidence["Profile status ".Length..].Split(';', StringSplitOptions.TrimEntries);
        var status = Normalize(fields[0]);
        var identified = status is not ("" or "unknown");
        var warning = identified && status != "open" ? $"Profile status is {status}."
            : row.Check == 2 && row.Outcome == VisibilityReport.Discrepancy
                ? "Profile and expected opening status disagree." : null;
        if (row.Check == 2 && fields.Length > 1 && fields[1].Equals("expected open False", StringComparison.OrdinalIgnoreCase))
            warning = $"The roster indicates a closure. {warning}".TrimEnd();
        return new(url, store, id, identified, warning);
    }

    private bool Internal(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.IsDefaultPort
        && uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase);

    private static bool PrivacyPage(string url)
    {
        var words = Normalize(Uri.UnescapeDataString(new Uri(url).Segments.Last())).Split(' ');
        return words.Contains("privacy") && (words.Contains("policy") || words.Contains("notice"));
    }

    private static Address? Parse(string url)
    {
        var parts = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var words = Normalize(Uri.UnescapeDataString(parts[^1])).Split(' ');
        var number = Array.FindIndex(words, w => w.Length > 0 && w.All(char.IsAsciiDigit));
        if (number < 1 || number >= words.Length - 1) return null;
        return new(parts[^2].ToLowerInvariant(), string.Join(" ", words[..number]), words[number],
            string.Join(" ", words[(number + 1)..]));
    }

    private static string Normalize(string value) =>
        string.Join(" ", Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value switch
        {
            "n" => "north", "s" => "south", "w" => "west", "e" => "east",
            "st" => "street", "ave" => "avenue", "rd" => "road", "dr" => "drive",
            "blvd" => "boulevard", "ln" => "lane", "pkwy" => "parkway", "hwy" => "highway",
            _ => m.Value
        }));
}
