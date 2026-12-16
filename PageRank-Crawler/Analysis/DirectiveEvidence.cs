using System.Text.RegularExpressions;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Analysis;

internal static partial class DirectiveEvidence
{
    [GeneratedRegex(@"(?:^|[,;\s])(?<name>max-image-preview|max-video-preview|max-snippet|unavailable_after)\s*:\s*(?<value>.*?)(?=\s*[,;]\s*[a-z][a-z_\-]+(?:[:,;\s]|$)|$)|(?:^|[,;\s])(?<name>indexifembedded|noimageindex|noarchive|nocache|noindex|nofollow|nosnippet|nopreview|notranslate|none|all|index|follow)(?=$|[,;\s])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Directives();

    internal static List<DirectiveObservation> Read(SnapshotPage page)
    {
        var result = new List<DirectiveObservation>();
        ReadMeta(page.Document?.Raw, "raw meta");
        ReadMeta(page.Document?.Rendered, "rendered meta");
        if (page.Http?.ResponseHeaders.TryGetValue("X-Robots-Tag", out var headers) == true)
        {
            foreach (var header in headers)
            {
                var agent = "*";
                var scopes = Regex.Matches(header, @"(?:^|,\s*)(?<agent>[a-z][\w-]*)\s*:\s*", RegexOptions.IgnoreCase)
                    .Where(m => m.Groups["agent"].Value.ToLowerInvariant() is not ("max-image-preview" or "max-video-preview" or "max-snippet" or "unavailable_after"));
                var start = 0;
                foreach (var scope in scopes)
                {
                    Parse("HTTP X-Robots-Tag", agent, header[start..scope.Index]);
                    agent = scope.Groups["agent"].Value.ToLowerInvariant();
                    start = scope.Index + scope.Length;
                }
                Parse("HTTP X-Robots-Tag", agent, header[start..]);
            }
        }
        return result;

        void ReadMeta(DocumentEvidence? doc, string source)
        {
            if (doc == null) return;
            foreach (var meta in doc.Metadata)
            {
                if (meta.Name is "robots" or "googlebot" or "googlebot-image")
                    Parse(source, meta.Name == "robots" ? "*" : meta.Name, meta.Value);
                if (meta.Name == "google" && meta.Value.Equals("notranslate", StringComparison.OrdinalIgnoreCase))
                    result.Add(new(source, "*", "notranslate", null));
            }
        }
        void Parse(string source, string agent, string text)
        {
            foreach (Match m in Directives().Matches(text))
            {
                var name = m.Groups["name"].Value.ToLowerInvariant();
                var value = m.Groups["value"].Success ? m.Groups["value"].Value.Trim() : null;
                DateTimeOffset? expiry = null;
                if (name == "unavailable_after" && value != null && Regex.IsMatch(value, @"(?:Z|GMT|UTC|[+-]\d\d:?\d\d)$", RegexOptions.IgnoreCase) &&
                    DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var date))
                    expiry = date;
                result.Add(new(source, agent, name, value, expiry));
                if (name == "none")
                {
                    result.Add(new(source, agent, "nofollow", null));
                    result.Add(new(source, agent, "noindex", null));
                }
            }
        }
    }
}
