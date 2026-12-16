using System.Globalization;
using System.Text.RegularExpressions;
using PageRank_Crawler.Crawling;

namespace PageRank_Crawler.Evidence;

// One subject in one representation. Numeric strings are invariant; no implicit value for an absent cell.
public sealed partial class EvidenceRecord
{
    public string Kind { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Source { get; set; } = "";
    public Dictionary<string, string> Values { get; set; } = [];

    internal static EvidenceRecord At(string kind, string subject, string source) =>
        new()
        {
            Kind = kind,
            Subject = Clean(subject),
            Source = Clean(source),
        };

    internal void Put(string key, object? value)
    {
        if (value is double number && !double.IsFinite(number))
            return;
        var text = value switch
        {
            null => null,
            bool flag => flag ? "true" : "false",
            DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(text))
            Values[key] = Clean(text);
    }

    [GeneratedRegex(
        @"(?i)([?&](?:[^=&\s]*(?:token|signature|password|secret|credential)|key|api_key|sig)=)[^&#\s]*",
        RegexOptions.NonBacktracking
    )]
    private static partial Regex SensitiveQuery();

    internal static string Clean(string text)
    {
        if (
            text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
        )
            return "[embedded URI]";
        var clean = SensitiveQuery().Replace(EvidencePrivacy.StripUserInfo(text), "$1[redacted]");
        return clean[..Math.Min(clean.Length, 512)];
    }
}
