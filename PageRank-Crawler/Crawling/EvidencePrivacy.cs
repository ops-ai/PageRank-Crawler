using System.Text.RegularExpressions;

namespace PageRank_Crawler.Crawling;

internal static partial class EvidencePrivacy
{
    [GeneratedRegex(@"(//)[^\s/?#<>]*@", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UrlUserInfo();

    internal static string StripUserInfo(string? value) => value is null ? "" :
        value.Contains('@') && value.Contains("//", StringComparison.Ordinal) ? UrlUserInfo().Replace(value, "$1") : value;
}
