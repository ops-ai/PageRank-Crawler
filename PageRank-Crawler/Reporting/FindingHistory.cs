using System.Globalization;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Reporting;

public sealed record HistoryRow(
    string Id, string Status, string LastVerifiedState, DateTimeOffset? LastVerifiedAt,
    int? PreviousPages, int ObservedPages, int? NetChange,
    IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Unverified,
    string ScopeNote, IReadOnlyList<string> Predecessors, IReadOnlyList<FindingEvidence> PriorEvidence,
    string Subject, string Check, bool HasCurrent)
{
    // Subject lists can include query terms. Only page membership determines reach.
    internal bool PageMixChanged { get; init; }
}

public static class FindingHistory
{
    private const string Broken = "error-with-inbound-links";

    private static string Host(RunSnapshot run) =>
        (run.Host.Length == 0 && Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var uri)
            ? uri.Host : run.Host).TrimEnd('.').ToLowerInvariant();

    private static string Start(RunSnapshot run) =>
        Uri.TryCreate(run.StartUrl, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Query) : run.StartUrl;

    private static bool Earlier(RunSnapshot current, RunSnapshot prior) =>
        prior.CrawledAt != default && prior.CrawledAt < current.CrawledAt && Host(prior) == Host(current) &&
        Start(prior) == Start(current) && Uri.TryCreate(current.StartUrl, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.TrimEnd('.') == Host(current);

    public static IReadOnlyList<HistoryRow> Compare(RunSnapshot current, IEnumerable<RunSnapshot> prior) =>
        Fold(current, prior.Where(run => Earlier(current, run)).OrderBy(run => run.CrawledAt)
            .DistinctBy(run => (Start(run), run.CrawledAt.UtcTicks)));

    public static IReadOnlyList<HistoryRow> CompareSaved(RunSnapshot current, string runsRoot,
        CancellationToken cancellationToken = default)
    {
        // Folder names can reflect a copy date. Index just identities and paths, never an array
        // of deserialized captures. The second pass releases each run after updating the checks.
        var host = Host(current);
        if (host.Length == 0 || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            return Compare(current, []);
        var paths = RunSnapshotStore.List(runsRoot, host);
        var directory = Path.Combine(runsRoot, host);
        var index = new Dictionary<(long Ticks, string Start), string>();
        if (Directory.Exists(directory))
        {
            foreach (var folder in Directory.EnumerateDirectories(directory))
                if (DateTime.TryParseExact(Path.GetFileName(folder), "yyyyMMdd-HHmmss",
                        System.Globalization.CultureInfo.InvariantCulture, default, out _) &&
                    !File.Exists(Path.Combine(folder, "snapshot.json")))
                    Gap(folder, nameof(FileNotFoundException));
        }
        foreach (var path in paths)
            if (Read(path) is { } run && Earlier(current, run))
                index.TryAdd((run.CrawledAt.UtcTicks, Start(run)), path);
        return Fold(current, Ordered());

        IEnumerable<RunSnapshot> Ordered()
        {
            foreach (var (key, path) in index.OrderBy(pair => pair.Key.Ticks))
                if (Read(path) is { } run && Earlier(current, run) && key == (run.CrawledAt.UtcTicks, Start(run)))
                    yield return run;
        }

        RunSnapshot? Read(string path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var run = RunSnapshotStore.Load(path, hydrateEvidence: false);
                if (!Readable(run)) throw new InvalidDataException();
                return run;
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException
                or InvalidDataException or UnauthorizedAccessException)
            {
                Gap(Path.GetDirectoryName(path)!, ex.GetType().Name);
                return null;
            }
        }

        void Gap(string folder, string reason)
        {
            var gap = EvidenceRecord.At("historyGap", Path.GetFileName(folder), "historical snapshot");
            if (current.Study.Any(r => r.Kind == gap.Kind && r.Subject == gap.Subject)) return;
            gap.Put("reason", reason);
            current.Study.Add(gap);
        }
    }

    // JSON may explicitly null non-nullable fields. Reject malformed records before
    // constructing lookups or applying any observations to the running history.
    private static bool Readable(RunSnapshot run)
    {
        static bool ValidStudy(List<EvidenceRecord>? study) =>
            study?.All(r => r?.Kind != null && r.Subject != null && r.Source != null &&
                r.Values?.Values.All(v => v != null) == true) == true;

        static bool ValidDocument(DocumentEvidence? doc) =>
            doc == null || (doc.Anchors?.All(a => a?.Href != null) == true && ValidStudy(doc.Study) &&
                doc.Alternates?.All(a => a?.Name != null && a.Value != null) == true);

        return run.CrawledAt != default && run.Host != null && run.StartUrl != null &&
            run.Pages?.All(p => p is { Url: not null, Title: not null, H1: not null, Canonical: not null,
                MetaDescription: not null, IndexableReason: not null, CoverageState: not null, JsonLdTypes: not null,
                MetaRobots: not null, XRobotsTag: not null } &&
                p.Redirects?.All(h => h?.From != null && h.To != null) == true &&
                ValidStudy(p.Study) && ValidDocument(p.Document?.Raw) && ValidDocument(p.Document?.Rendered)) == true &&
            (run.OptionalImports == null || run.OptionalImports.Crux?.All(c => c?.Page != null &&
                c.Subject != null && c.FormFactor != null && c.Scope != null) == true) &&
            run.Pages.DistinctBy(p => p.Url).Count() == run.Pages.Count &&
            run.Issues?.All(i => i?.Code != null && i.Url != null && i.Detail != null) == true &&
            run.Links?.All(l => l?.From != null && l.To != null) == true &&
            run.Queries?.All(q => q?.Query != null && q.Page != null) == true &&
            run.KeywordHits?.All(h => h?.Keyword != null && h.Url != null) == true &&
            run.Duplicates?.All(d => d?.Url != null && d.OtherUrl != null) == true &&
            (run.Visibility == null || run.Visibility.Findings?.All(v => v?.Subject != null &&
                v.Surface != null && v.Evidence != null && v.Outcome != null) == true);
    }

    // The same property query can describe different search surfaces and filter populations.
    // Clear it only with a measured period moving in the same direction as the two captures.
    private sealed record QueryScope(DateOnly Start, DateOnly End, string Source,
        KeyValuePair<string, string>[] Filters)
    {
        internal static QueryScope? Read(RunSnapshot run)
        {
            if (!run.GscImported || run.Gsc is not { } gsc ||
                !DateOnly.TryParseExact(gsc.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, default, out var start) ||
                !DateOnly.TryParseExact(gsc.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, default, out var end) ||
                end < start) return null;
            // The API importer requests Web queries without additional filters. Its source includes the property.
            if (gsc.Csv == null)
                return gsc.Source?.StartsWith("Search Console API (", StringComparison.Ordinal) == true
                    ? new(start, end, gsc.Source, [new("Search type", "web")]) : null;
            if (gsc.Csv.Filters is not { } filters || filters.Any(f => string.IsNullOrWhiteSpace(f.Key) ||
                    string.IsNullOrWhiteSpace(f.Value)) ||
                filters.Count(f => f.Key.Equals("Search type", StringComparison.OrdinalIgnoreCase)) != 1)
                return null;
            var ordered = filters.Select(f => new KeyValuePair<string, string>(f.Key.Trim().ToUpperInvariant(),
                    f.Key.Equals("Search type", StringComparison.OrdinalIgnoreCase) ? f.Value.ToLowerInvariant() : f.Value))
                .OrderBy(f => f.Key, StringComparer.Ordinal).ThenBy(f => f.Value, StringComparer.Ordinal).ToArray();
            return new(start, end, gsc.Source, ordered);
        }

        internal bool Comparable(QueryScope? other, bool later) => other != null &&
            other.Source == Source && Filters.SequenceEqual(other.Filters) &&
            End.DayNumber - Start.DayNumber == other.End.DayNumber - other.Start.DayNumber &&
            (later ? End > other.End : End < other.End);
    }

    private sealed record Key(string Check, string Subject, string? Page = null);
    private sealed record Observation(string Id, string Family, string Subject, DateTimeOffset At,
        CrawlLimits? Limits, string Start, string? Representation, string? Profile, string[] Members, FindingEvidence[] Evidence, QueryScope? Scope);

    private sealed class Track(Observation? current)
    {
        public Observation? Current { get; } = current;
        public Observation? Previous { get; set; }
        public DateTimeOffset? Cleared { get; set; }
        public bool Open => Previous != null && Cleared == null;
        public bool Removed { get; set; }
        public bool Stale { get; set; }
    }

    private static Key Identity(Finding finding, FindingEvidence e) => e.Check switch
    {
        Broken => new(e.Check, e.Subject, e.SourceUrl),
        "near-duplicate" when e.TargetUrl != null => string.CompareOrdinal(e.Subject, e.TargetUrl) < 0
            ? new(e.Check, e.Subject, e.TargetUrl) : new(e.Check, e.TargetUrl, e.Subject),
        "rendered-content-loss" or "rendered-noindex-change" or "repeated-description" or
            "location-doorway-review" => new(e.Check, e.PageUrl ?? e.Subject),
        "poor-crux" or "hreflang-return-link" or
            "striking-distance" or "query-missing-from-keywords" or "keyword-cannibalization" =>
            new(e.Check, e.Subject, e.PageUrl),
        _ when e.Surface.Length > 0 => new(e.Check, finding.Subject),
        _ => new(e.Check, e.Subject)
    };

    private static Dictionary<Key, Observation> Observations(RunSnapshot run, Coverage coverage)
    {
        var result = new Dictionary<Key, Observation>();
        foreach (var finding in FindingBuilder.Build(run))
        {
            var members = finding.PageUrls.ToArray();
            foreach (var group in finding.Evidence.GroupBy(e => Identity(finding, e)))
            {
                var key = group.Key;
                var page = key.Check == Broken ? key.Page : group.First().PageUrl;
                result[key] = new(finding.Id, finding.Family, finding.Subject, run.CrawledAt, run.Limits,
                    coverage.StartUrl, coverage.Representation(page), coverage.Profile(page), members, group.ToArray(), coverage.Scope);
            }
        }
        return result;
    }

    private static IReadOnlyList<HistoryRow> Fold(RunSnapshot current, IEnumerable<RunSnapshot> ordered)
    {
        var now = new Coverage(current);
        var tracks = Observations(current, now).ToDictionary(pair => pair.Key, pair => new Track(pair.Value));
        // A later crawl can import an older field-data export. Keep the latest measurement
        // per URL, device and metric, including good periods before the first poor import.
        var latest = new Dictionary<Key, DateTimeOffset>();
        var lastGood = new Dictionary<Key, DateTimeOffset>();
        foreach (var run in ordered)
        {
            var coverage = new Coverage(run);
            var positives = Observations(run, coverage);
            foreach (var metric in SignalChecks.CruxPeriods(run).Where(m => !m.Poor))
            {
                var key = new Key("poor-crux", metric.Subject, metric.Page);
                if (metric.End > lastGood.GetValueOrDefault(key)) lastGood[key] = metric.End;
            }
            foreach (var (key, period) in coverage.Periods)
                if (period > latest.GetValueOrDefault(key)) latest[key] = period;
            foreach (var (key, positive) in positives)
            {
                if (key.Check == "poor-crux" && positive.Evidence[0].ObservedAt < latest.GetValueOrDefault(key)) continue;
                if (!tracks.TryGetValue(key, out var track)) tracks.Add(key, track = new(null));
                track.Previous = positive;
                track.Cleared = null;
            }
            foreach (var (key, track) in tracks)
                // A clear between two positives must be comparable in both directions. An
                // older reimport after that clear does not prove a regression.
                if (!positives.ContainsKey(key) && coverage.IsFresh(key, latest) &&
                    (track.Previous == null || coverage.Clear(key, track.Previous)) &&
                    (track.Current == null || coverage.Clear(key, track.Current)))
                    track.Cleared = run.CrawledAt;
        }

        // A split may give two current IDs to one old group. Assign each continuing check
        // to its actual successor and keep unmatched checks with an unambiguous successor.
        var successors = tracks.Values.Where(t => t.Open && t.Current != null)
            .GroupBy(t => t.Previous!.Id).ToDictionary(g => g.Key, g => g.Select(t => t.Current!.Id).Distinct().ToArray());
        string Group(Track t) => t.Current?.Id ??
            (successors.GetValueOrDefault(t.Previous!.Id) is [var id] ? id : t.Previous.Id);
        foreach (var (key, track) in tracks)
        {
            track.Stale = !now.IsFresh(key, latest);
            if (track.Stale && lastGood.TryGetValue(key, out var good) && good == latest[key])
                track.Cleared = good;
            if (track.Current == null)
                track.Removed = !track.Stale && now.Clear(key, track.Previous!);
        }

        var gaps = current.Study.Count(r => r.Kind == "historyGap");
        return tracks.Values.Where(t => t.Current != null || t.Open || !t.Removed).GroupBy(Group)
            .Select(g => Row(g.Key, g.ToArray(), current.CrawledAt, gaps))
            .OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
    }

    private static HistoryRow Row(string id, Track[] tracks, DateTimeOffset at, int gaps)
    {
        var before = tracks.Where(t => t.Open).Select(t => t.Previous!).ToArray();
        var active = tracks.Where(t => t.Current != null).Select(t => t.Current!).ToArray();
        var deferred = tracks.Where(t => t.Current == null && !t.Removed).Select(t => t.Previous!).ToArray();
        var cleared = tracks.Where(t => t.Removed).Select(t => t.Previous!).ToArray();
        var status = active.Length == 0 ? deferred.Length > 0 ? "Unverified" : "Resolved"
            : before.Length > 0 ? "Persistent"
            : tracks.Any(t => t.Current != null && t.Previous != null) ? "Regression"
            : tracks.Where(t => t.Current != null).All(t => t.Cleared != null) ? "New" : "Baseline";
        var stale = tracks.Any(t => t.Current != null && t.Stale);
        if (stale) status = "Partial";
        var oldPages = Pages(before);
        var pages = Pages(active);
        var reference = active.FirstOrDefault() ?? before.FirstOrDefault() ?? deferred[0];
        // A group may contain continuing members and pages never checked before. A positive
        // today establishes reach, but only a previously verified clear establishes an increase.
        var incomplete = tracks.Any(t => t.Current != null && (t.Stale || t.Cleared == null &&
            (t.Previous == null || !Comparable(t.Current, t.Previous))));
        var notes = new List<string>();
        if (stale) notes.Add("An imported CrUX period is older than the latest saved measurement.");
        if (incomplete && status != "Baseline") notes.Add("Some current pages lack a comparable prior check.");
        if (deferred.Length > 0) notes.Add("Comparable recheck unavailable. Review the saved inputs and crawl coverage.");
        if (status == "Baseline") notes.Add("First comparable observation.");
        if (gaps > 0) notes.Add($"History gap ({gaps} unreadable or missing snapshots).");
        var lastClear = before.Length == 0 && (status == "Unverified" ||
            stale && tracks.All(t => t.Stale && t.Cleared != null));
        var verified = tracks.Where(t => t.Current != null)
            .Select(t => t.Stale ? t.Previous ?? t.Current! : t.Current!).ToArray();
        var last = lastClear ? tracks.Max(t => t.Cleared) : status == "Resolved" ? at :
            (verified.Length > 0 ? verified : deferred).Max(o => o.Evidence.Max(e => e.ObservedAt ?? o.At));
        return new(id, status, status == "Resolved" || lastClear ? "Clear" : "Present",
            last == default(DateTimeOffset) ? null : last,
            status == "Baseline" ? null : oldPages.Count, pages.Count,
            incomplete || deferred.Length > 0 ? null : pages.Count - oldPages.Count,
            status == "Baseline" || stale ? [] : Subjects(active).Except(Subjects(before)).ToArray(),
            Subjects(cleared).Except(Subjects(active)).Except(Subjects(deferred)).ToArray(), Subjects(deferred), string.Join(" ", notes),
            tracks.Select(t => t.Previous?.Id).OfType<string>().Distinct().Order().ToArray(),
            tracks.Where(t => t.Previous != null).SelectMany(t => t.Previous!.Evidence).ToArray(), reference.Subject, reference.Family, active.Length > 0)
        {
            PageMixChanged = !pages.SetEquals(oldPages)
        };

        static HashSet<string> Pages(Observation[] rows) => rows.SelectMany(o => o.Evidence)
            .SelectMany(e => e.Check == "near-duplicate" ? new[] { e.PageUrl, e.TargetUrl } : [e.PageUrl])
            .OfType<string>().ToHashSet();

        static string[] Subjects(Observation[] rows) => rows.SelectMany(o => o.Evidence)
            .SelectMany(e => e.Check switch
            {
                "striking-distance" or "query-missing-from-keywords" when e.PageUrl != null => new[] { $"{e.Subject} on {e.PageUrl}" },
                "near-duplicate" when e.TargetUrl != null => [e.Subject, e.TargetUrl],
                _ => [e.PageUrl ?? e.Subject]
            }).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    private static bool Comparable(Observation current, Observation previous)
    {
        var evidence = current.Evidence[0];
        if (evidence.Surface.Length > 0 || evidence.Check is "poor-crux" or "indexable-not-indexed" or "google-canonical-mismatch")
            return evidence.ObservedAt > previous.Evidence[0].ObservedAt;
        if (evidence.Check is "striking-distance" or "query-missing-from-keywords" or "gsc-page-not-crawled")
            return current.Scope?.Comparable(previous.Scope, true) == true;
        if (evidence.Check is "high-pagerank-low-impressions" or "keyword-on-low-pagerank-page")
            return false;
        return current.Limits == previous.Limits && current.Representation == previous.Representation &&
            SameProfile(evidence.Check, current.Profile, previous.Profile);
    }

    private static bool SameProfile(string check, string? current, string? previous) => check switch
    {
        "rendered-content-loss" or "rendered-noindex-change" => current != null && current == previous,
        "rendered-only-links" or "rendered-only-content" or "location-doorway-review" or
            "repeated-description" or "hreflang-return-link" => current == previous,
        _ => true
    };

    // Whitelist only positive evidence of a clean check. Absence in Issues, an unrelated
    // successful page fetch or a missing optional input is never enough.
    private sealed class Coverage(RunSnapshot run)
    {
        public string StartUrl { get; } = Start(run);
        public QueryScope? Scope { get; } = QueryScope.Read(run);
        private readonly Dictionary<string, SnapshotPage> pages = run.Pages.ToDictionary(p => p.Url);
        private readonly SnapshotEvidence pageEvidence = SnapshotEvidence.For(run);
        private readonly ILookup<string, SnapshotLink> outgoing = run.Links.ToLookup(l => l.From);
        private readonly ILookup<string, KeywordHit> keywords = run.KeywordHits.ToLookup(h => h.Keyword,
            StringComparer.Ordinal);
        private readonly ILookup<(string, string), GscQueryRow> queries = run.Queries.ToLookup(q => (q.Query, q.Page));

        public Dictionary<Key, DateTimeOffset> Periods { get; } = SignalChecks.CruxPeriods(run)
            .GroupBy(r => new Key("poor-crux", r.Subject, r.Page)).ToDictionary(g => g.Key, g => g.Max(r => r.End));

        public bool IsFresh(Key key, Dictionary<Key, DateTimeOffset> latest) =>
            key.Check != "poor-crux" || Periods.GetValueOrDefault(key) >= latest.GetValueOrDefault(key);

        // PageFetcher hashes the user agent, viewport and representation into this field.
        public string? Profile(string? url)
        {
            if (url == null || !pages.TryGetValue(url, out var page)) return null;
            var profile = pageEvidence.Study(page).FirstOrDefault(r => r.Kind == "fingerprint")?.Values.GetValueOrDefault("comparison");
            return string.IsNullOrWhiteSpace(profile) ? null : profile;
        }

        public string? Representation(string? url) =>
            url == null || !pages.TryGetValue(url, out var p) ? null :
            pageEvidence.Document(p)?.Rendered != null ? "rendered" : pageEvidence.Document(p)?.Raw != null ? "raw" : p.Diagnostics?.Representation;

        private bool Fetched(string url, out SnapshotPage page) =>
            pages.TryGetValue(url, out page!) && page is { StatusCode: 200, RobotsAllowed: true, GscOnly: false }
            && string.IsNullOrWhiteSpace(page.Error) && string.IsNullOrWhiteSpace(page.Http?.Error)
            && page.Http is not ({ BodyTruncated: true } or { TextTruncated: true } or { ReceivedHeaders: false }
                or { TransportError.Length: > 0 } or { Status: >= 400 });

        public bool Clear(Key key, Observation observation)
        {
            var (check, subject, source) = key;
            var evidence = observation.Evidence[0];
            bool comparable = observation.Start == StartUrl && observation.Limits == run.Limits;
            if (check == "poor-crux")
                return source != null && Fetched(source, out var measured) &&
                    (measured.FinalUrl == "" || measured.FinalUrl == source) &&
                    SignalChecks.CanRecheckCrux(run, evidence, run.CrawledAt > observation.At);
            if (!SameProfile(check, Profile(evidence.PageUrl), observation.Profile)) return false;
            if (check == "hreflang-return-link")
                return comparable && source != null && Representation(source) == observation.Representation &&
                    Fetched(source, out var origin) && SignalChecks.CanRecheck(check, origin, pageEvidence) &&
                    Fetched(subject, out var destination) && SignalChecks.CanRecheck(check, destination, pageEvidence) &&
                    origin.Diagnostics!.Alternates.Any(a => a.Target == subject && !string.IsNullOrWhiteSpace(a.Language)) &&
                    pageEvidence.Study(destination).Any(r => r.Kind == "alternate" && r.Subject == source &&
                        r.Source is "raw HTML" or "rendered DOM" or "HTTP Link" or "sitemap" &&
                        !string.IsNullOrWhiteSpace(r.Values.GetValueOrDefault("language")));
            if (evidence.Surface.Length > 0)
            {
                // These checks emit Context only for a successful comparison. Other
                // context rows (e.g. peers without a profile) do not confirm a clear.
                return run.Visibility?.Findings.Any(v => v.Check is 1 or 2 or 4 &&
                    $"visibility-{v.Check}-{v.Surface}" == check && v.Subject == evidence.Subject &&
                    v.Outcome == VisibilityReport.Context && v.ObservedAt != default &&
                    (evidence.ObservedAt == null || (run.CrawledAt > observation.At
                        ? v.ObservedAt > evidence.ObservedAt : v.ObservedAt < evidence.ObservedAt))) == true;
            }
            if (check is "striking-distance" or "query-missing-from-keywords")
                return Scope?.Comparable(observation.Scope, run.CrawledAt > observation.At) == true &&
                    queries[(subject, source ?? "")].Any(q =>
                        q.Impressions > 0 && (check == "striking-distance"
                            ? q.Position > 0 && q.Position is <= 1 or > 20
                            : keywords[subject].Any()));
            if (check == "keyword-cannibalization")
            {
                if (!comparable || source == null || !Fetched(source, out _) ||
                    Representation(source) != observation.Representation) return false;
                // Sparse hits omit unmatched pages. Require an explicit page observation before
                // reporting a removal, including when a single competitor remains.
                var hits = keywords[subject];
                if (!hits.Any(hit => hit.Url == source)) return false;
                var competitors = Analysis.IssueDetector.CompetingPages(hits, pages).ToHashSet();
                if (!competitors.Contains(source)) return true;
                return competitors.Count == 1 && observation.Members.Length >= 2 &&
                    observation.Members.All(url => Fetched(url, out _) && hits.Any(hit => hit.Url == url));
            }
            if (check == "keyword-without-page")
                return keywords[subject].Any(hit => (hit.H1Hits > 0 || hit.TitleHits > 0 || hit.UrlHits > 0) &&
                    Fetched(hit.Url, out var match) && match.Indexable);
            if (check == Broken)
            {
                if (source == null) return Fetched(subject, out _);
                if (!Fetched(source, out var from)) return false;
                var links = outgoing[source];
                if (links.Any(l => l.To == subject && !l.External && !l.Nofollow))
                    return Fetched(subject, out _);
                return Representation(source) is { } mode && mode == observation.Representation
                    && from.OutboundLinks == links.Count() && pageEvidence.Document(from) != null
                    && Analysis.SiteDiagnostics.Effective(pageEvidence.Document(from)) is { SampleLimitReached: false } document
                    && !document.Anchors.Any(a => a.Href == subject);
            }

            if (!Fetched(subject, out var page)) return false;
            bool indexed = page.Indexable;
            var boundary = evidence.ObservedAt is { } observed && observed != default ? observed : observation.At;
            bool inspection = run.GscImported && page.InspectedAt is { } inspected && inspected != default &&
                page.GooglePageFetchState is null or "SUCCESSFUL" &&
                (run.CrawledAt > observation.At ? inspected > boundary : inspected < boundary);
            if (observation.Representation != null && observation.Representation != Representation(subject))
                return false;
            return check switch
            {
                "rendered-content-loss" or "rendered-noindex-change" =>
                    comparable && SignalChecks.CanRecheck(check, page, pageEvidence),
                // Cluster checks are rebuilt from the snapshot. All former peers must still
                // be eligible for the detector before an absent member can count as cleared.
                "repeated-description" or "location-doorway-review" =>
                    comparable && observation.Members.Length >= 2 && observation.Members.All(url =>
                        Fetched(url, out var peer) && (check == "location-doorway-review"
                            ? SignalChecks.CanRecheckLocation(peer, observation.Subject, pageEvidence)
                            : SignalChecks.CanRecheck(check, peer, pageEvidence))),
                "not-fetched" or "robots-blocked-but-linked" => true,
                "redirect-chain" or "redirect-loop" => page.Redirects.Count == 0 && page.FinalUrl == subject ||
                    page.Redirects is [var hop] && hop.From == subject && hop.To != subject && hop.To == page.FinalUrl,
                "missing-title" => indexed && !string.IsNullOrWhiteSpace(page.Title),
                "missing-h1" => indexed && !string.IsNullOrWhiteSpace(page.H1),
                "missing-meta-description" => indexed && !string.IsNullOrWhiteSpace(page.MetaDescription),
                "missing-structured-data" => indexed && observation.Evidence.All(e =>
                    e.Value.StartsWith("Missing ", StringComparison.Ordinal) &&
                    e.Value[8..].Split(", ").All(type => type.Length > 0 &&
                        page.JsonLdTypes.Split(',', StringSplitOptions.TrimEntries).Contains(type, StringComparer.OrdinalIgnoreCase))),
                "canonical-points-elsewhere" => page.Canonical == subject,
                "noindex-with-inbound-links" => indexed && pageEvidence.Document(page) != null
                    && !Crawling.PageExtractor.HasDirective(page.MetaRobots, "noindex")
                    && !Crawling.PageExtractor.HasDirective(page.XRobotsTag, "noindex"),
                "orphan-page" => run.Links.Any(l => l.To == subject && !l.External && !l.Nofollow && Fetched(l.From, out _)),
                "rendered-only-content" or "rendered-only-links" =>
                    pageEvidence.Document(page) is { Raw.SampleLimitReached: false, Rendered.SampleLimitReached: false,
                        TokenComparisonPartial: not true } && (check == "rendered-only-links"
                        ? page.RenderedOnlyLinks == 0 : page.RawWordCount > 0 && page.WordCount > 0 &&
                            !Analysis.IssueDetector.RenderedOnlyContent(page)),
                "duplicate-h1" or "duplicate-title" => comparable && indexed && observation.Members.Length >= 2 &&
                    observation.Members.All(url => Fetched(url, out var peer) && peer.Indexable && Field(peer).Length > 0)
                    && pages.Values.Count(p => p.Indexable && Field(p).Equals(Field(page), StringComparison.OrdinalIgnoreCase)) == 1,
                "near-duplicate" => source != null && Fetched(source, out var other) &&
                    Fingerprint(page, out var a) && Fingerprint(other, out var b) && Analysis.SimHash.Distance(a, b) > 3,
                "gsc-page-not-crawled" => page.HasSearchPerformanceRow == true &&
                    Scope?.Comparable(observation.Scope, run.CrawledAt > observation.At) == true,
                "indexable-not-indexed" => indexed && inspection && page.IndexVerdict == "PASS" &&
                    !page.CoverageState.Contains("not indexed", StringComparison.OrdinalIgnoreCase) &&
                    !page.CoverageState.Contains("excluded", StringComparison.OrdinalIgnoreCase),
                "google-canonical-mismatch" => inspection && page.GoogleCanonical ==
                    (page.Canonical.Length == 0 ? page.Url : page.Canonical),
                // The configured low-impression threshold is absent from saved snapshots.
                // A changed rule can hide the same observations on an unchanged page.
                "high-pagerank-low-impressions" => false,
                _ => false
            };

            string Field(SnapshotPage p) => (check == "duplicate-title" ? p.Title : p.H1).Trim();

            static bool Fingerprint(SnapshotPage p, out ulong hash) =>
                ulong.TryParse(p.SimHash, System.Globalization.NumberStyles.HexNumber, null, out hash) && p.WordCount >= 50;
        }
    }
}
