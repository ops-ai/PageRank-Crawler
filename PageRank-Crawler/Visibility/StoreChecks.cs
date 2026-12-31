using System.Globalization;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Visibility.VisibilityReport;

namespace PageRank_Crawler.Visibility;

internal static class StoreChecks
{
    internal static List<EvidenceRecord> OwnedEntities(StoreInput s, List<EvidenceRecord>? rows)
    {
        if (rows == null)
            return [];
        return rows.Where(e =>
                e.Kind.StartsWith("schema.")
                && IsBusiness(e.Kind[7..])
                && (
                    s.EntityId != null
                        ? (
                            e.Subject == s.EntityId
                            || Uri.TryCreate(new Uri(s.Url), e.Subject, out var entityUri)
                                && entityUri.AbsoluteUri == s.EntityId
                        )
                        : e.Values.GetValueOrDefault("url") == s.Url
                            && Same(e.Values.GetValueOrDefault("name"), s.Name)
                )
            )
            .ToList();
    }

    private static bool IsBusiness(string type) =>
        type
            is "LocalBusiness"
                or "Organization"
                or "AutomotiveBusiness"
                or "AutoWash"
                or "CarWash"
                or "Store"
                or "Restaurant"
                or "ProfessionalService";

    internal static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a)
        && !string.IsNullOrWhiteSpace(b)
        && string.Join(' ', a.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Equals(
                string.Join(' ', b.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
                StringComparison.OrdinalIgnoreCase
            );

    internal static void Apply(
        VisibilityReport report,
        VisibilityInputs plan,
        RunSnapshot run,
        Dictionary<string, SnapshotPage> pages,
        string? runDirectory = null
    )
    {
        var at = plan.SearchAt ?? run.CrawledAt;
        var joined = new List<(StoreInput Store, ProfileInput Profile)>();
        foreach (var s in plan.Stores)
        {
            var matches = plan
                .Profiles.Where(p =>
                    p.StoreId == s.StoreId && p.ProfileId == s.ProfileId && p.At <= at
                )
                .OrderByDescending(p => p.At)
                .ToArray();
            var p = matches.FirstOrDefault();
            var subject = $"{s.StoreId} | {s.ProfileId ?? "profile unassigned"} | {s.Url}";
            var source = plan.Source + " @ " + plan.ObservedAt?.ToString("O");
            void Add(int id, string outcome, string detail) =>
                report.Add(
                    id,
                    subject,
                    p?.At ?? run.CrawledAt,
                    outcome,
                    p == null ? source : source + "; " + p.Source + " @ " + p.At.ToString("O"),
                    detail
                );
            var restrictions = plan
                .Notices.Where(n =>
                    n.Kind == "review restriction" && n.Subject == s.ProfileId && Active(n, at)
                )
                .ToList();
            if (restrictions.Count == 0)
                Add(
                    6,
                    Missing,
                    "No dated owner notice or explicit public warning covering the requested time."
                );
            foreach (var n in restrictions)
                report.Add(
                    6,
                    subject,
                    n.At,
                    Confirmed,
                    n.Source,
                    $"{n.Detail}; effective {n.Start:O} through {n.End:O}."
                );
            var local =
                s.TimeZone == null
                    ? (DateTimeOffset?)null
                    : TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone));
            var day = local.HasValue
                ? (DateOnly?)DateOnly.FromDateTime(local.Value.DateTime)
                : null;
            if (day.HasValue)
            {
                var page = pages.GetValueOrDefault(s.Url);
                var attached = false;
                if (page != null && page.Document == null && !string.IsNullOrWhiteSpace(runDirectory))
                {
                    var evidence = Reporting.RunSnapshotStore.LoadPageEvidence(runDirectory, page.Url);
                    if (evidence != null)
                    {
                        page.Document = evidence.Document;
                        attached = true;
                    }
                }
                var markup = page?.Document?.Rendered?.Study;
                var owner = HoursOwner(s, p, markup);
                var publisher = PageHours(markup, owner, day.Value);
                var roster = Schedule(s.Hours.On(day.Value));
                var profile = Schedule(p?.Hours.On(day.Value));
                var yesterday = day.Value.AddDays(-1);
                var minute = local!.Value.Hour * 60 + local.Value.Minute;
                var rosterOpen = OpenAt(roster, Schedule(s.Hours.On(yesterday)), minute);
                var profileOpen = OpenAt(profile, Schedule(p?.Hours.On(yesterday)), minute);
                var publisherOpen = OpenAt(publisher, PageHours(markup, owner, yesterday), minute);
                var conflictingStates =
                    new[] { rosterOpen, profileOpen, publisherOpen }
                        .Where(state => state != "unknown")
                        .Distinct()
                        .Count() > 1;
                var values = new[] { roster, profile, publisher }
                    .OfType<string>()
                    .Distinct()
                    .ToArray();
                Add(
                    1,
                    values.Length > 1 || conflictingStates ? Discrepancy
                        : roster == null
                        || profile == null
                        || publisher == null
                        || rosterOpen == "unknown"
                        || profileOpen == "unknown"
                        || publisherOpen == "unknown"
                            ? Missing
                        : Context,
                    $"{local:O} ({s.TimeZone}); roster {roster ?? "unknown"}; profile {profile ?? "unknown"}; rendered page {publisher ?? "unknown"}; roster open at time: {rosterOpen}; profile open at time: {profileOpen}; rendered page open at time: {publisherOpen}."
                );
                if (attached && page != null)
                    page.Document = null;
            }
            else
                Add(1, Missing, "Store time zone unavailable.");
            if (p == null)
            {
                foreach (var id in new[] { 2, 3, 4, 5 })
                    Add(
                        id,
                        Missing,
                        "No dated profile observation matching both stable IDs at the requested time."
                    );
                continue;
            }
            joined.Add((s, p));
            bool planned = day.HasValue && (s.ClosedFrom.HasValue || s.ReopensOn.HasValue);
            bool? expected = planned
                ? (
                    !s.ClosedFrom.HasValue && day < s.ReopensOn
                        ? null
                        : !(
                            s.ClosedFrom.HasValue
                            && day >= s.ClosedFrom
                            && (!s.ReopensOn.HasValue || day < s.ReopensOn)
                        )
                )
                : s.ExpectedOpen;
            if (day == null && (s.ClosedFrom != null || s.ReopensOn != null))
                expected = null;
            if (local.HasValue)
            {
                var observedDay = DateOnly.FromDateTime(
                    TimeZoneInfo
                        .ConvertTime(p.At, TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone!))
                        .DateTime
                );
                if (new[] { s.ClosedFrom, s.ReopensOn }.Any(d => d > observedDay && d <= day))
                    expected = null;
            }
            var status = p.Status?.ToLowerInvariant();
            Add(
                2,
                status is not ("open" or "temporarily closed") || expected == null
                    ? Missing
                    : (expected.Value == (status == "open") ? Context : Discrepancy),
                $"Profile status {status ?? "unknown"}; expected open {expected?.ToString() ?? "unknown"}; closure {s.ClosedFrom} to reopening {s.ReopensOn}; local date {day} ({s.TimeZone}); broad local queries."
            );
            var peers = plan
                .Stores.Where(other =>
                    other.StoreId != s.StoreId
                    && (
                        Same(other.Address, s.Address)
                        || Same(other.Name, s.Name)
                        || other.Url == p.LandingUrl
                    )
                )
                .Select(o => o.StoreId)
                .Take(12)
                .ToArray();
            Add(
                3,
                status == "duplicate" ? Confirmed
                    : status == null && peers.Length == 0 ? Missing
                    : Context,
                $"Profile status {status ?? "unknown"}; duplicate of {p.DuplicateOf ?? "unspecified"}; roster address {s.Address}; profile address {p.Address}; profile URL {p.LandingUrl}; similar store IDs [{string.Join(", ", peers)}]."
            );
            var differences = new List<string>();
            var unknown = new List<string>();
            foreach (
                var (field, actual, wanted) in new[]
                {
                    ("address", p.Address, s.Address),
                    ("category", p.Category, s.Category),
                    ("phone", p.Phone, s.Phone),
                    (
                        "hours",
                        day.HasValue ? Schedule(p.Hours.On(day.Value)) : null,
                        day.HasValue ? Schedule(s.Hours.On(day.Value)) : null
                    ),
                }
            )
            {
                if (
                    actual == null
                    && p.FieldsComplete
                    && (
                        field != "hours"
                        || day.HasValue && p.Hours.Weekly.Count == 0 && p.Hours.Special.Count == 0
                    )
                )
                    differences.Add(field + ": missing in profile");
                else if (actual == null || wanted == null)
                    unknown.Add(field);
                else if (
                    !(field == "phone" ? Digits(actual) == Digits(wanted) : Same(actual, wanted))
                )
                    differences.Add($"{field}: profile [{actual}], roster [{wanted}]");
            }
            Add(
                4,
                differences.Count > 0 ? Discrepancy
                    : unknown.Count > 0 ? Missing
                    : Context,
                $"Compared address, category, phone and hours. Differences [{string.Join("; ", differences)}]; unavailable [{string.Join(", ", unknown)}]."
            );
            var prior = matches
                .Skip(1)
                .FirstOrDefault(o =>
                    o.ReviewCoverage == p.ReviewCoverage
                    && o.Source == p.Source
                    && p.ReviewCoverage != null
                );
            Add(
                5,
                p.ReviewCount == null && p.Rating == null ? Missing : Context,
                $"Coverage {p.ReviewCoverage ?? "unknown"}; count {p.ReviewCount}; rating {p.Rating}; "
                    + (
                        prior == null
                            ? "no comparable prior observation"
                            : $"prior {prior.At:O}, count {prior.ReviewCount}, rating {prior.Rating}; count change {p.ReviewCount - prior.ReviewCount}, rating change {p.Rating - prior.Rating}"
                    )
            );
        }
        foreach (var n in plan.Notices.Where(n => n.Kind == "account suspension" && Active(n, at)))
        {
            var members = joined
                .Where(j => j.Profile.AccountId == n.Subject)
                .Select(j =>
                    $"{j.Store.StoreId}/{j.Profile.ProfileId} ({j.Profile.Source} @ {j.Profile.At:O})"
                )
                .ToArray();
            report.Add(
                7,
                n.Subject,
                n.At,
                Confirmed,
                n.Source,
                $"{n.Detail}; effective {n.Start:O} through {n.End:O}; matched store/profile IDs [{string.Join(", ", members)}]."
            );
        }
    }

    private static bool Active(NoticeInput n, DateTimeOffset at) =>
        n.At <= at && n.Start <= at && (n.End == null || n.End >= at);

    private static string Digits(string s) => string.Concat(s.Where(char.IsAsciiDigit));

    internal static string? Schedule(string? hours)
    {
        if (string.IsNullOrWhiteSpace(hours))
            return null;
        if (hours.Trim().Equals("closed", StringComparison.OrdinalIgnoreCase))
            return "closed";
        var intervals = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var piece in hours.Split(','))
        {
            var times = piece.Trim().Split('-');
            if (
                times.Length != 2
                || Minutes(times[0]) is not { } a
                || Minutes(times[1]) is not { } b
                || a >= 1440
                || a == b
            )
                return null;
            intervals.Add($"{a / 60:00}:{a % 60:00}-{b / 60:00}:{b % 60:00}");
        }
        return string.Join(",", intervals);
    }

    private static int? Minutes(string s) =>
        s.Trim() == "24:00" ? 1440
        : TimeOnly.TryParseExact(
            s.Trim(),
            ["H:mm", "HH:mm", "HH:mm:ss"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var t
        )
        && t.Second == 0
            ? t.Hour * 60 + t.Minute
        : null;

    private static string OpenAt(string? today, string? yesterday, int minute)
    {
        bool Open(string? value, bool prior) =>
            value != null
            && value != "closed"
            && value
                .Split(',')
                .Any(interval =>
                {
                    var split = interval.Split('-');
                    int start = Minutes(split[0])!.Value,
                        end = Minutes(split[1])!.Value;
                    return prior
                        ? end < start && minute < end
                        : minute >= start && (end < start || minute < end);
                });
        if (Open(today, false) || Open(yesterday, true))
            return "yes";
        return today == null || yesterday == null ? "unknown" : "no";
    }

    private static EvidenceRecord? HoursOwner(
        StoreInput store,
        ProfileInput? profile,
        List<EvidenceRecord>? markup
    )
    {
        if (markup == null)
            return null;
        var identified = OwnedEntities(store, markup).DistinctBy(e => e.Subject).ToList();
        if (identified.Count != 0 || store.EntityId != null)
            return identified.Count == 1 ? identified[0] : null;

        var street = store.Address ?? profile?.Address;
        var phone = store.Phone ?? profile?.Phone;
        if (string.IsNullOrWhiteSpace(street))
            return null;
        bool Matches(EvidenceRecord e)
        {
            if (
                !e.Kind.StartsWith("schema.")
                || !IsBusiness(e.Kind[7..])
                || e.Subject != e.Values.GetValueOrDefault("path")
                || e.Values.ContainsKey("unresolvedId")
                || e.Values.ContainsKey("url")
                || e.Values.ContainsKey("multipleAddresses")
                || (
                    e.Values.ContainsKey("parent")
                    && e.Values.GetValueOrDefault("relation") is not ("@graph" or "mainEntity")
                )
            )
                return false;

            var name = e.Values.GetValueOrDefault("name");
            var telephone = e.Values.GetValueOrDefault("telephone");
            var compareName =
                !string.IsNullOrWhiteSpace(store.Name) && !string.IsNullOrWhiteSpace(name);
            var comparePhone =
                !string.IsNullOrWhiteSpace(phone) && !string.IsNullOrWhiteSpace(telephone);
            if (
                (!compareName && !comparePhone)
                || (compareName && !Same(name, store.Name))
                || (comparePhone && !SamePhone(phone!, telephone!))
            )
                return false;

            var addresses = markup
                .Where(a =>
                    a.Values.GetValueOrDefault("parent") == e.Subject
                    && a.Values.GetValueOrDefault("relation") == "address"
                )
                .Take(2)
                .ToArray();
            if (addresses.Length == 0)
                return Same(e.Values.GetValueOrDefault("address"), street);
            return addresses.Length == 1
                && addresses[0].Kind == "schema.PostalAddress"
                && Same(addresses[0].Values.GetValueOrDefault("streetAddress"), street);
        }
        var candidates = markup.Where(Matches).DistinctBy(e => e.Subject).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static bool SamePhone(string left, string right)
    {
        static string Normalize(string value)
        {
            var digits = Digits(value);
            return digits.Length == 11 && digits[0] == '1' ? digits[1..] : digits;
        }
        var number = Normalize(left);
        return number.Length >= 7 && number == Normalize(right);
    }

    private static string? PageHours(
        List<EvidenceRecord>? markup,
        EvidenceRecord? owner,
        DateOnly day
    )
    {
        if (markup == null || owner == null)
            return null;
        var rows = markup.Where(r =>
            r.Kind == "schema.OpeningHoursSpecification"
            && r.Values.GetValueOrDefault("parent") == owner.Subject
            && r.Values.GetValueOrDefault("relation")
                is "openingHoursSpecification"
                    or "specialOpeningHoursSpecification"
        );
        var special = new List<string>();
        var regular = new List<string>();
        foreach (var r in rows)
        {
            var v = r.Values;
            bool holiday = v.GetValueOrDefault("relation") == "specialOpeningHoursSpecification";
            DateOnly? from = Parse("validFrom"),
                through = Parse("validThrough");
            DateOnly? Parse(string k) =>
                DateOnly.TryParseExact(
                    v.GetValueOrDefault(k),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var d
                )
                    ? d
                    : null;
            if (
                v.ContainsKey("validFrom") && from == null
                || v.ContainsKey("validThrough") && through == null
                || holiday && from == null && through == null
                || day < from
                || day > through
            )
                continue;
            var days = v.GetValueOrDefault("dayOfWeek")
                ?.Split(" | ")
                .Select(x => x.Split('/').Last())
                .ToArray();
            if (
                days != null
                    && !days.Contains(day.DayOfWeek.ToString(), StringComparer.OrdinalIgnoreCase)
                || days == null && !holiday
            )
                continue;
            var opens = v.GetValueOrDefault("opens");
            var closes = v.GetValueOrDefault("closes");
            var value =
                Minutes(opens ?? "") == 0 && Minutes(closes ?? "") == 0
                    ? "closed"
                    : Schedule(opens + "-" + closes);
            if (value == null)
                return null;
            (holiday ? special : regular).Add(value);
        }
        return Schedule(string.Join(",", special.Count > 0 ? special : regular));
    }
}
