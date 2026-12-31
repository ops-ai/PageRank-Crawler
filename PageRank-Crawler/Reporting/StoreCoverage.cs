using System.Globalization;
using System.Text.RegularExpressions;
using OfficeOpenXml;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Reporting;

internal sealed record CityMarket(string City, string Region, string Country);

internal sealed record StoreSite(string Id, string Brand, string Url, string Address, double? Latitude,
    double? Longitude, bool Eligible, string Reason, string Source, DateTimeOffset? ObservedAt)
{
    public CityMarket? Market { get; init; }
    public bool CanBeDirectory { get; init; }
    // Keep site-wide holds separate from page-only failures such as absent coordinates.
    public string? LocationId { get; init; }
    public string[] StatusHolds { get; init; } = [];
    public string[] IdentityHolds { get; init; } = [];
}

internal static class StoreCoverage
{
    // Page failures apply to this URL. Identity, coordinate and operating holds follow the physical site.
    private sealed class Candidate(string url)
    {
        public string Url { get; } = url;
        public SnapshotPage? Page;
        public InventoryStore? Store;
        public List<VisibilityFinding> Visibility = [];
        public HashSet<string> Ids = [];
        public HashSet<string> Holds = [];
        public HashSet<string> StatusHolds = [];
        public HashSet<string> Sources = [];
        public string BrandId = "";
        public string DisplayName = "";
        public Dictionary<string, string> Addresses = [];
        public void AddAddress(string address) =>
            Addresses.TryAdd(NeighborhoodInputs.Normalize(address.Replace(',', ' ')), address);
        public string Address => string.Join(" | ", Addresses.Values);
        public (double Lat, double Lng)? Point;
        public CityMarket? Market;
        public bool CanBeDirectory;
        public string Failure = "";
        public string Id => Ids.Count == 1 ? Ids.Single() : Url;
    }

    internal static IReadOnlyList<StoreSite> Build(RunSnapshot run, NeighborhoodInputs inputs, bool cities = false)
    {
        inputs.ValidateTargets(run);
        var evidence = SnapshotEvidence.For(run);
        var rows = new Dictionary<string, Candidate>();
        Candidate At(string url)
        {
            if (!rows.TryGetValue(url, out var row)) rows.Add(url, row = new(url));
            return row;
        }

        foreach (var store in inputs.Stores)
        {
            var row = At(store.Url);
            row.Store = store;
            row.Ids.Add(store.LocationId);
            row.Sources.Add($"{store.Source} @ {store.ObservedAt:O}");
            if (!store.Active) row.StatusHolds.Add("Inactive");
        }
        if (run.Visibility is { } visibility)
        {
            foreach (var url in visibility.StoreUrls) At(url);
            foreach (var finding in visibility.Findings.Where(f => f.Check == 2 && f.ObservedAt != default))
            {
                // StoreChecks emits "store ID | profile ID | URL" for the closure comparison.
                var parts = finding.Subject.Split(" | ", 3, StringSplitOptions.TrimEntries);
                if (parts.Length != 3 || parts[0].Length == 0) continue;
                var row = At(parts[2]);
                row.Ids.Add(parts[0]);
                row.Visibility.Add(finding);
                row.Sources.Add($"{finding.Source} @ {finding.ObservedAt:O}");
                foreach (var field in finding.Evidence.Split(';', StringSplitOptions.TrimEntries))
                {
                    if (field.Equals("expected open False", StringComparison.OrdinalIgnoreCase))
                        row.StatusHolds.Add("Closed");
                    const string prefix = "Profile status ";
                    if (!field.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var status = field[prefix.Length..].Replace('_', ' ');
                    if (status.EndsWith("closed", StringComparison.OrdinalIgnoreCase)) row.StatusHolds.Add("Closed");
                    else row.StatusHolds.UnionWith(StatusLabels([status]));
                }
            }
        }
        foreach (var page in run.Pages)
            if (rows.ContainsKey(page.Url) || evidence.Study(page).Any(r => r.Kind is "owner" or "location" or "locationGeo"))
                At(page.Url).Page = page;

        foreach (var row in rows.Values) ReadPage(run, row, cities, evidence);
        // A noncanonical page can carry the only saved owner or closure evidence.
        foreach (var row in rows.Values)
        {
            if (row.Page is not { CanonicalDiffers: false } page || page.Canonical == row.Url ||
                !rows.TryGetValue(page.Canonical, out var target) || target.Page?.Canonical != target.Url ||
                !NeighborhoodInputs.Internal(run, row.Url) || !NeighborhoodInputs.Internal(run, target.Url)) continue;
            target.Ids.UnionWith(row.Ids);
            row.Ids.UnionWith(target.Ids);
            if (row.Ids.Count == 0) row.Ids.Add(target.Url);
        }
        var byId = rows.Values.SelectMany(r => r.Ids.Select(id => (id, r))).ToLookup(t => t.id, t => t.r);
        foreach (var group in byId)
        {
            if (group.Any(r => r.Ids.Count > 1)) Hold(group, "Ambiguous store identity");
            if (group.Where(r => r.Point != null).Select(r => r.Point).Distinct().Count() > 1)
                Hold(group, "Conflicting coordinates");
        }

        // Never join a roster by proximity. Exact duplicate points or addresses need one identity.
        foreach (var group in rows.Values.Where(r => r.Point != null).GroupBy(r => r.Point))
            CheckIdentity(group);
        // A missing page still contributes roster evidence. Address alone cannot prove a join.
        foreach (var group in rows.Values.SelectMany(row => row.Addresses.Keys.Select(address => (address, row)))
            .GroupBy(pair => pair.address, pair => pair.row))
            if (group.Select(r => r.Id).Distinct().Count() > 1) Hold(group, "Ambiguous physical identity");

        var sites = new List<StoreSite>();
        foreach (var group in rows.Values.GroupBy(r => r.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            // Point matches can bring in evidence absent from the canonical page.
            if (ConflictingBrands(group)) Hold(group, "Conflicting brands");
            if (ConflictingAddresses(group)) Hold(group, "Conflicting addresses");
            var brands = group.Select(r => r.BrandId).Where(b => b != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var holds = group.SelectMany(r => r.Holds).Distinct().Order(StringComparer.Ordinal).ToArray();
            var statuses = group.SelectMany(r => r.StatusHolds).Distinct().Order(StringComparer.Ordinal).ToArray();
            var sources = string.Join(" | ", group.SelectMany(r => r.Sources).Distinct());
            var chosen = false;
            foreach (var row in group.OrderByDescending(r => r.Store != null).ThenBy(r => r.Url, StringComparer.Ordinal))
            {
                var reason = string.Join("; ", holds.Concat(statuses).Append(row.Failure).Where(s => s != ""));
                if (reason == "" && chosen) reason = "Duplicate page for this site";
                chosen |= reason == "";
                var date = row.Page != null ? run.CrawledAt :
                    row.Store?.ObservedAt ?? row.Visibility.Max(f => (DateTimeOffset?)f.ObservedAt);
                var brand = brands.Length == 1 ? brands[0] : row.BrandId != "" ? row.BrandId : row.DisplayName;
                sites.Add(new(row.Id, brand, row.Url, row.Address, row.Point?.Lat, row.Point?.Lng,
                    reason == "", reason, sources, date == default(DateTimeOffset) ? null : date)
                {
                    Market = row.Market,
                    // Canonical joins may have supplied a branch identity after ReadPage.
                    CanBeDirectory = row.CanBeDirectory && row.Ids.Count == 0 && holds.Length == 0 && statuses.Length == 0,
                    LocationId = row.Ids.Count == 1 && !rows.ContainsKey(row.Id) ? row.Id : null,
                    StatusHolds = statuses,
                    IdentityHolds = holds
                });
            }
        }
        return sites;
    }

    internal static IEnumerable<string> PageStatus(SnapshotPage page, SnapshotEvidence? evidence = null)
    {
        var document = evidence?.Document(page) ?? page.Document;
        var headings = (document?.Raw?.Headings ?? []).Concat(document?.Rendered?.Headings ?? [])
            .Select(h => h.Value).Append(page.Title).Append(page.H1);
        return StatusLabels(headings.Select(ForThisStore));

        string ForThisStore(string text)
        {
            // A title or heading can prefix the notice with the location named in its slug.
            var parts = text.Split(['–', '—', '|', ':'], 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !Uri.TryCreate(page.Url, UriKind.Absolute, out var url)) return text;
            var slug = url.Segments.Last().Trim('/').Replace('-', ' ');
            return (slug + " ").StartsWith(parts[0] + " ", StringComparison.OrdinalIgnoreCase) ? parts[1] : text;
        }
    }

    // Match a status heading, not incidental copy about another location or a day's hours.
    private static IEnumerable<string> StatusLabels(IEnumerable<string> headings)
    {
        foreach (var heading in headings)
        {
            var match = Regex.Match(heading.Trim(),
                @"\A(?:(?:this |our )?(?:location|store|car wash)(?: is)?[\s:–—-]+)?(coming soon|opening soon|(?:temporarily |permanently )?closed|inactive)[.!\s]*\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            var status = match.Groups[1].Value.ToLowerInvariant();
            yield return char.ToUpperInvariant(status[0]) + status[1..];
        }
    }

    private static void Hold(IEnumerable<Candidate> rows, string reason)
    {
        foreach (var row in rows) row.Holds.Add(reason);
    }

    private static bool ConflictingAddresses(IEnumerable<Candidate> group) =>
        group.SelectMany(r => r.Addresses.Keys).Distinct().Count() > 1;

    private static bool ConflictingBrands(IEnumerable<Candidate> group)
    {
        var verified = group.Any(r => r.BrandId != "");
        return group.Select(r => verified ? r.BrandId : r.DisplayName).Where(b => b != "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
    }

    private static void CheckIdentity(IEnumerable<Candidate> rows)
    {
        var group = rows.ToArray();
        if (group.Length < 2) return;
        if (group.SelectMany(r => r.Ids).Distinct().Count() > 1 ||
            ConflictingBrands(group) || ConflictingAddresses(group))
        {
            Hold(group, "Ambiguous physical identity");
            return;
        }

        var id = group.SelectMany(r => r.Ids).FirstOrDefault()
            ?? group.Select(r => r.Url).Order(StringComparer.Ordinal).First();
        foreach (var row in group) row.Ids.Add(id);
    }

    private static void ReadPage(RunSnapshot run, Candidate row, bool cities, SnapshotEvidence evidence)
    {
        if (row.Store is { } store)
        {
            row.BrandId = store.BrandId;
            row.AddAddress(store.Address);
        }
        if (row.Page is not { } page)
        {
            row.Failure = "Missing page";
            return;
        }

        var study = evidence.Study(page);
        var owners = study.Where(r => r.Kind == "owner").ToList();
        var locations = study.Where(r => r.Kind == "location").ToList();
        var geo = study.Where(r => r.Kind == "locationGeo").ToList();
        var addresses = study.Where(r => r.Kind == "address").ToList();
        if (owners.Count == 0 && row.Store == null) row.Sources.Add("Crawl only");
        foreach (var record in owners.Concat(locations).Concat(geo).Concat(addresses))
            if (record.Source.Length > 0) row.Sources.Add(record.Source);

        var brands = owners.Select(o => Value(o, "brandId")).Append(row.BrandId)
            .Where(b => b != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        row.BrandId = brands.FirstOrDefault() ?? "";
        if (brands.Length > 1) row.Holds.Add("Conflicting brands");
        foreach (var owner in owners)
        {
            var id = Value(owner, "locationId");
            if (id.Length > 0) row.Ids.Add(id);
            if (bool.TryParse(Value(owner, "active"), out var active) && !active) row.StatusHolds.Add("Inactive");
        }

        bool UnownedPage() => owners.Count == 0 && row.Ids.Count == 0 &&
            run.Visibility?.StoreUrls.Contains(row.Url) != true && row.StatusHolds.Count == 0;
        if (cities) row.StatusHolds.UnionWith(PageStatus(page, evidence));
        if (cities && locations.Count > 0)
        {
            var organizations = study.Where(r => r.Kind == "entity" &&
                Value(r, "type").Equals("Organization", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (organizations.Length > 0)
            {
                // An owner ID identifies the page, but does not turn a corporate address into a branch.
                locations.RemoveAll(l => organizations.Any(o => o.Subject == l.Subject &&
                    (o.Source.Length == 0 || o.Source == l.Source)));
                if (locations.Count == 0)
                {
                    row.CanBeDirectory = UnownedPage();
                    row.Failure = addresses.Count == 0 ? "Organization markup only" : "Organization address only";
                    return;
                }
                KeepBranchChildren(page, locations, addresses, geo, evidence);
            }
        }
        var names = locations.Select(l => Value(l, "name")).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var marketFailure = cities ? ReadMarket(row, addresses) : "";
        var streets = addresses.Select(a => string.Join(", ", new[] { "street", "locality", "region", "postalCode", "countryCode" }
            .Select(key => Value(a, key)).Where(s => s != ""))).Where(s => s != "")
            .DistinctBy(s => cities ? NeighborhoodInputs.Normalize(s) : s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length > 1 || streets.Length > 1)
        {
            row.Market = null;
            row.CanBeDirectory = cities && UnownedPage();
            row.Failure = "Directory or multiple businesses" + (marketFailure == "" ? "" : "; " + marketFailure);
            return;
        }
        row.DisplayName = names.FirstOrDefault() ?? "";
        if (streets.Length == 1) row.AddAddress(streets[0]);
        if (row.Addresses.Count > 1) row.Holds.Add("Conflicting addresses");
        if (!cities) row.StatusHolds.UnionWith(PageStatus(page, evidence));
        if (!NeighborhoodInputs.Internal(run, row.Url)) row.Failure = "External or unsafe URL";
        else if (page.GscOnly || page.StatusCode != 200) row.Failure = $"No HTTP 200 page ({page.StatusCode})";
        else if (!page.Indexable) row.Failure = "Not indexable";
        else if (page.Canonical != row.Url || page.CanonicalDiffers || (page.FinalUrl != "" && page.FinalUrl != row.Url))
            row.Failure = "Not self-canonical or redirected";
        else if (!cities && geo.Count == 0) row.Failure = "Missing coordinates";
        if (marketFailure != "")
            row.Failure = row.Failure == "" ? marketFailure : row.Failure + "; " + marketFailure;

        var points = geo.Select(Point).Distinct().ToArray();
        if (points.Contains(null)) row.Holds.Add("Invalid coordinates");
        else if (points.Length > 1) row.Holds.Add("Conflicting coordinates");
        else row.Point = points.FirstOrDefault();
    }

    // Subject paths can repeat in raw and rendered markup. Resolve each parent in
    // its own document and keep only evidence directly attributed to a branch.
    private static void KeepBranchChildren(SnapshotPage page, List<EvidenceRecord> branches,
        List<EvidenceRecord> addresses, List<EvidenceRecord> geo, SnapshotEvidence evidence)
    {
        var children = new HashSet<(string Subject, string Source)>();
        var capture = evidence.Document(page);
        foreach (var document in new[] { capture?.Raw, capture?.Rendered })
        {
            if (document == null) continue;
            var parents = document.Study.Where(r => r.Kind.StartsWith("schema.", StringComparison.Ordinal)
                && branches.Any(b => b.Subject == r.Subject && b.Source == r.Source))
                .Select(r => r.Subject).Where(s => s.Length > 0).ToHashSet();
            foreach (var record in document.Study)
                if (parents.Contains(Value(record, "parent")))
                    children.Add((record.Subject, record.Source));
        }
        addresses.RemoveAll(r => !children.Contains((r.Subject, r.Source)));
        geo.RemoveAll(r => !children.Contains((r.Subject, r.Source)));
    }

    private static string ReadMarket(Candidate row, List<EvidenceRecord> addresses)
    {
        string Field(EvidenceRecord a, string key) => NeighborhoodInputs.Normalize(Value(a, key));
        var markets = addresses.Select(a => new CityMarket(Field(a, "locality"), Field(a, "region"), Field(a, "countryCode")))
            .Distinct().ToArray();
        if (markets.Length > 1 || markets.Any(m => m.City.Contains('|') || m.Region.Contains('|') || m.Country.Contains('|')))
            return "Conflicting city, region or country code";
        if (markets is not [{ City.Length: > 0, Region.Length: > 0, Country.Length: > 0 } market])
            return "Missing structured locality, region or country code";
        row.Market = market;
        return "";
    }

    private static string Value(EvidenceRecord record, string key) => record.Values.GetValueOrDefault(key, "").Trim();

    private static (double, double)? Point(EvidenceRecord record)
    {
        // PublisherAnalysis stores integer degrees scaled by 10^7, also 10^6 on older data.
        var e7 = record.Values.ContainsKey("latE7") || record.Values.ContainsKey("lngE7");
        var scale = e7 ? 1e7 : 1e6;
        if (int.TryParse(Value(record, e7 ? "latE7" : "latE6"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lat)
            && int.TryParse(Value(record, e7 ? "lngE7" : "lngE6"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lng)
            && Math.Abs(lat / scale) <= 90 && Math.Abs(lng / scale) <= 180)
            return (lat / scale, lng / scale);
        return null;
    }

    internal static void Write(ExcelPackage package, IReadOnlyList<StoreSite> sites, int limit = WorkbookNavigation.MaxDataRows)
    {
        if (sites.Count == 0) return;
        ExcelReport.Add(package, "Store Coverage", sites.Select(s => new
        {
            s.Id, s.Brand, s.Eligible, s.Reason, s.Address, s.Url, s.Latitude, s.Longitude,
            ObservedAt = s.ObservedAt?.ToString("O"), s.Source
        }), limit: limit);
    }
}
