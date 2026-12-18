using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Imports;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record DemandExport(string Source, string Market, string Language, DateOnly Captured,
    string Keywords, string? Rankings = null, string? Gsc = null, string? Device = null,
    string? SiteDomain = null, bool UseSnapshotGsc = false);

internal sealed record DemandScope(string Source, string Market, string Language, string Device, string SiteDomain);
internal sealed record DemandTerm(string Query, string Canonical, int? Volume, string VolumeSource,
    string Cluster, string Intent, string Action, string Reference);
internal sealed record Ranking(string Query, string Domain, string Url, int? Position, string Reference)
{
    internal bool IsOwned(DemandScope scope) => Domain == scope.SiteDomain ||
        Domain.EndsWith("." + scope.SiteDomain, StringComparison.Ordinal);
}

internal sealed record DemandSample(DemandScope Scope, DateOnly Captured, DemandTerm[] Terms,
    Ranking[] Rankings, RunSnapshot? Search, string[] Paths, string RankingFile);

internal static class DemandImport
{
    internal static string Key(string value) => NeighborhoodInputs.Normalize(value);

    internal static DemandSample[] Read(SearchInputs plan, string directory, RunSnapshot run)
    {
        if (plan.DemandExports == null || plan.DemandExports.Any(x => x == null))
            throw new InvalidDataException("Supply an array of dated demand exports.");
        var samples = new List<DemandSample>();
        var scopes = new HashSet<(DemandScope, DateOnly)>();
        foreach (var spec in plan.DemandExports)
        {
            var market = spec.Market?.Trim().ToUpperInvariant() ?? "";
            var language = spec.Language?.Trim().ToLowerInvariant() ?? "";
            var device = spec.Device?.Trim().ToLowerInvariant() ?? "unknown";
            var site = (spec.SiteDomain ?? run.Host).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(spec.Source) || spec.Captured == default ||
                (market != "ALL" && (market.Length != 2 || !market.All(char.IsAsciiLetter))) ||
                language.Length == 0 || device.Length == 0 || Uri.CheckHostName(site) == UriHostNameType.Unknown)
                throw new InvalidDataException("Specify source, market code, language, site domain and capture date.");
            var scope = new DemandScope(spec.Source.Trim(), market, language, device, site);
            if (!scopes.Add((scope, spec.Captured)))
                throw new InvalidDataException("Duplicate demand scope and capture date.");

            var paths = new List<string>();
            string Csv(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(@"\\") || path.StartsWith("//") || path.Contains("://"))
                    throw new InvalidDataException("Supply local CSV files for demand evidence.");
                var absolute = Path.GetFullPath(path, directory);
                paths.Add(absolute);
                return absolute;
            }

            var terms = ReadTerms(Csv(spec.Keywords), scope, spec.Captured);
            var rankings = spec.Rankings == null ? [] : ReadRankings(Csv(spec.Rankings), scope, spec.Captured);
            if (spec.UseSnapshotGsc && (spec.Gsc != null || market != "ALL" || language != "all" || device != "all"))
                throw new InvalidDataException("Use unsegmented snapshot Search Console only for ALL/all/all without a GSC file.");
            var search = spec.Gsc != null ? ReadSearch(Csv(spec.Gsc), scope, spec.Captured, run, plan.Baseline)
                : spec.UseSnapshotGsc ? SnapshotSearch(run, plan.Baseline, spec.Captured) : null;
            samples.Add(new(scope, spec.Captured, terms, rankings, search, paths.ToArray(),
                Path.GetFileName(spec.Rankings) ?? "No ranking export"));
        }
        return samples.OrderBy(s => s.Captured).ToArray();
    }

    private static DemandTerm[] ReadTerms(string path, DemandScope scope, DateOnly date)
    {
        var terms = new Dictionary<string, DemandTerm>();
        foreach (var row in Rows(path, scope, date, "Keyword", "Monthly searches"))
        {
            var query = row.Query("Keyword");
            var volume = row.Get("Monthly searches");
            int? searches = volume == "" ? null : row.Count(volume);
            var owner = row.Get("Alias of");
            var term = new DemandTerm(query, owner == "" ? query : owner, searches, row.Get("Volume source"),
                row.Get("Cluster"), row.Get("Intent"), row.Get("Editorial action"), row.Reference);
            if (!terms.TryAdd(query, term)) throw row.Error("Duplicate keyword");
        }
        if (terms.Count == 0 || terms.Values.Any(t => !terms.TryGetValue(t.Canonical, out var root) || root.Query != root.Canonical) ||
            terms.Values.GroupBy(t => Key(t.Query)).Any(g => g.Select(t => Key(t.Canonical)).Distinct().Count() > 1))
            throw new InvalidDataException("Supply keywords and direct aliases of an unambiguous keyword in the same file.");
        return terms.Values.ToArray();
    }

    private static Ranking[] ReadRankings(string path, DemandScope scope, DateOnly date)
    {
        var rankings = new Dictionary<(string, string, string), Ranking>();
        foreach (var row in Rows(path, scope, date, "Query", "Domain", "Position", "Ranking URL"))
        {
            var query = row.Query("Query");
            var domain = row.Get("Domain").ToLowerInvariant();
            var url = row.Get("Ranking URL");
            var status = row.Get("Status").ToLowerInvariant();
            var lost = status == "lost";
            int? position = lost ? null : row.Count(row.Get("Position"));
            if (status is not ("" or "ranked" or "lost") || position == 0 || lost && row.Get("Position") != "" ||
                Uri.CheckHostName(domain) == UriHostNameType.Unknown ||
                OptionalImports.WebUrl(url) is not { } uri || !uri.IsWellFormedOriginalString() || EvidenceRecord.Clean(url) != url ||
                !(uri.Host == domain || uri.Host.EndsWith("." + domain, StringComparison.Ordinal)))
                throw row.Error("Invalid ranking status, domain, position or URL");
            if (!rankings.TryAdd((query, domain, url), new(query, domain, url, position, row.Reference)))
                throw row.Error("Duplicate ranking");
        }
        return rankings.Values.ToArray();
    }

    private static RunSnapshot? SnapshotSearch(RunSnapshot run, RunSnapshot? baseline, DateOnly captured)
    {
        var source = !run.GscImported && baseline?.GscImported == true ? baseline : run;
        if (!source.GscImported) return null;
        if (source.Gsc is not { } gsc || !Date(gsc.StartDate, out var start) || !Date(gsc.EndDate, out var end) ||
            end < start || end > captured || gsc.Csv?.Filters.Any(f =>
                f.Key.ToLowerInvariant() is "country" or "device" or "language") == true)
            throw new InvalidDataException("Expected unsegmented Search Console dates through the capture date.");
        return source;
    }

    private static RunSnapshot ReadSearch(string path, DemandScope scope, DateOnly captured, RunSnapshot run, RunSnapshot? baseline)
    {
        var summary = new GscSummary { Source = "GSC · " + Path.GetFileName(path) };
        var result = new RunSnapshot { Gsc = summary, GscImported = true };
        var keys = new HashSet<(string, string)>();
        foreach (var row in Rows(path, scope, captured, "Query", "Page", "Impressions", "Clicks", "Position", "Start", "End"))
        {
            var query = row.Query("Query");
            var page = row.Get("Page");
            var first = row.Get("Start");
            var last = row.Get("End");
            var rank = row.Get("Position");
            double position = 0;
            if (!Date(first, out var start) || !Date(last, out var end) || end < start || end > captured ||
                summary.StartDate != "" && (first != summary.StartDate || last != summary.EndDate) ||
                rank != "" && (!double.TryParse(rank, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out position)
                    || !double.IsFinite(position) || position < 1) ||
                page != "" && !NeighborhoodInputs.Internal(run, page) && (baseline == null || !NeighborhoodInputs.Internal(baseline, page)) ||
                !keys.Add((query, page)))
                throw row.Error("Use one GSC window with distinct internal query-page pairs or property totals");
            summary.StartDate = first;
            summary.EndDate = last;
            var metric = new GscQueryRow { Query = query, Page = page, Position = position,
                Impressions = row.Count(row.Get("Impressions")), Clicks = row.Count(row.Get("Clicks")) };
            if (page == "") result.PropertyQueries.Add(metric);
            else result.Queries.Add(metric);
        }
        return result;
    }

    private static bool Date(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private sealed record Row(string Reference, Dictionary<string, string> Fields)
    {
        internal InvalidDataException Error(string message) => new($"{message} at {Reference}.");
        internal string Get(string name) => Fields.GetValueOrDefault(name, "");
        internal string Query(string name) => LocalKeywords.Words(Get(name)).Length > 0
            ? Get(name) : throw Error("Missing query");
        internal int Count(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number : throw Error("Expected a non-negative integer");
    }

    private static IEnumerable<Row> Rows(string path, DemandScope scope, DateOnly captured, params string[] required)
    {
        using var csv = new TextFieldParser(path) { HasFieldsEnclosedInQuotes = true };
        csv.SetDelimiters(",");
        string[] ReadFields()
        {
            try { return csv.ReadFields() ?? throw new InvalidDataException("Missing CSV header or record."); }
            catch (MalformedLineException) { throw new InvalidDataException($"Malformed demand CSV near line {csv.ErrorLineNumber}."); }
        }
        var headers = ReadFields().Select(h => h.Trim() switch
        {
            "Ranking URL as exported" => "Ranking URL",
            var name when name == $"Monthly searches {scope.Market}" => "Monthly searches",
            var name when name == $"{scope.Market} position" => "Position",
            var name => name
        }).ToArray();
        if (headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length ||
            required.Except(headers, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException($"Missing or duplicate demand columns in {Path.GetFileName(path)}.");
        while (!csv.EndOfData)
        {
            var reference = $"{Path.GetFileName(path)}:{csv.LineNumber}";
            var fields = ReadFields();
            if (fields.Length != headers.Length) throw new InvalidDataException($"Wrong field count at {reference}.");
            var row = new Row(reference, headers.Zip(fields).ToDictionary(x => x.First, x => x.Second.Trim(), StringComparer.OrdinalIgnoreCase));
            foreach (var column in new[] { "Retrieved", "Date" })
                if (row.Fields.TryGetValue(column, out var text) && (!Date(text, out var date) || date != captured))
                    throw row.Error("Mismatched capture date");
            var market = row.Get("Market");
            var legacyUs = market == "English / United States" && scope is { Market: "US", Language: "en" };
            if (market != "" && !legacyUs && !market.Equals(scope.Market, StringComparison.OrdinalIgnoreCase) ||
                row.Get("Country") is { Length: > 0 } country && !country.Equals(scope.Market, StringComparison.OrdinalIgnoreCase) ||
                row.Get("Language") is { Length: > 0 } language && !language.Equals(scope.Language, StringComparison.OrdinalIgnoreCase) ||
                row.Get("Device") is { Length: > 0 } device && !device.Equals(scope.Device, StringComparison.OrdinalIgnoreCase))
                throw row.Error("Mismatched demand scope");
            yield return row;
        }
    }
}
