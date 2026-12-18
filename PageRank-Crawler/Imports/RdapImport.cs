using System.Globalization;
using System.Text.Json;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Imports;

internal static class RdapImport
{
    internal static List<RegistrationObservation> Read(
        IEnumerable<JsonElement> input,
        RunSnapshot run
    )
    {
        var site = OptionalImports.WebUrl(run.StartUrl);
        var domain = site == null ? null : DomainNames.RegistrationDomain(site.IdnHost);
        RegistrationObservation? newest = null;
        bool conflictingLatest = false;
        foreach (var entry in input)
        {
            var response = entry.Property("response");
            if (response.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected an RDAP capture with a response object.");
            if (response.Text("objectClassName") != "domain" || domain == null)
                continue;
            var reported = response.Text("ldhName") ?? response.Text("unicodeName");
            if (reported == null || !MatchesDomain(domain, reported))
                continue;
            if (
                OptionalImports.WebUrl(entry.Text("registryUrl")) is not { } registry
                || !OptionalImports.Timestamp(entry.Text("retrievedAt"), out var retrieved)
            )
                throw new InvalidDataException(
                    "RDAP domain record needs registryUrl and retrievedAt with an offset."
                );
            if (newest != null && newest.RetrievedAt > retrieved)
                continue;

            string? action = null;
            DateTimeOffset? latest = null;
            bool incomplete = false;
            if (response.Property("events") is { ValueKind: JsonValueKind.Array } events)
            {
                foreach (var item in events.EnumerateArray())
                {
                    var type = item.Text("eventAction");
                    if (type == null)
                        incomplete = true;
                    if (type is not ("registration" or "reregistration"))
                        continue;
                    if (
                        !OptionalImports.Timestamp(item.Text("eventDate"), out var date)
                        || date > retrieved
                    )
                    {
                        incomplete = true;
                        continue;
                    }
                    if (
                        latest == null
                        || date > latest
                        || date == latest && type == "reregistration"
                    )
                        (latest, action) = (date, type);
                }
            }
            if (response.Property("redacted") is { ValueKind: JsonValueKind.Array } redactions)
                incomplete |= redactions
                    .EnumerateArray()
                    .Any(r =>
                        new[] { "prePath", "postPath", "replacementPath" }.Any(key =>
                            r.Text(key)?.Contains("events", StringComparison.OrdinalIgnoreCase)
                            == true
                        )
                    );
            int? age = latest.HasValue ? (int)(retrieved - latest.Value).TotalDays : null;
            int? encoded = null;
            if (latest.HasValue && action == "reregistration" && !incomplete)
            {
                var days = (latest.Value.UtcDateTime.Date - new DateTime(1995, 1, 1)).Days;
                if (days is >= 0 and <= 32767)
                    encoded = days;
            }
            var coverage =
                latest == null ? "no observable registration event"
                : incomplete ? "visible registration event; history incomplete"
                : "observed registry event";
            var current = new RegistrationObservation(
                domain,
                registry.GetLeftPart(UriPartial.Path),
                retrieved,
                action,
                latest,
                age,
                encoded,
                coverage
            );
            if (newest?.RetrievedAt == retrieved)
                conflictingLatest |= newest != current;
            else
                conflictingLatest = false;
            newest = current;
        }
        if (conflictingLatest)
            throw new InvalidDataException(
                "Conflicting RDAP captures at the latest retrieval time."
            );
        return newest == null ? [] : [newest];
    }

    private static bool MatchesDomain(string domain, string reported)
    {
        try
        {
            return new IdnMapping()
                .GetAscii(reported.TrimEnd('.'))
                .Equals(domain, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
