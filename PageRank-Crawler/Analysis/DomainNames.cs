using System.Globalization;
using System.Net;

namespace PageRank_Crawler.Analysis;

internal static class DomainNames
{
    private static readonly Lazy<HashSet<string>> Rules = new(ReadRules);

    internal static string? Registrable(string host)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out _)) return null;
        string[] labels;
        try { labels = new IdnMapping().GetAscii(host.TrimEnd('.')).ToLowerInvariant().Split('.'); }
        catch (ArgumentException) { return null; }
        var suffixLength = 1;
        for (var i = 0; i < labels.Length; i++)
        {
            var suffix = string.Join('.', labels, i, labels.Length - i);
            if (Rules.Value.Contains("!" + suffix)) { suffixLength = labels.Length - i - 1; break; }
            if (Rules.Value.Contains(suffix)) suffixLength = Math.Max(suffixLength, labels.Length - i);
            if (i > 0 && Rules.Value.Contains("*." + suffix)) suffixLength = Math.Max(suffixLength, labels.Length - i + 1);
        }
        return labels.Length <= suffixLength ? null : string.Join('.', labels, labels.Length - suffixLength - 1, suffixLength + 1);
    }

    private static HashSet<string> ReadRules()
    {
        using var stream = typeof(DomainNames).Assembly.GetManifestResourceStream("PublicSuffixList")!;
        using var reader = new StreamReader(stream);
        var idn = new IdnMapping();
        var rules = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var prefix = line.StartsWith('!') ? "!" : line.StartsWith("*.") ? "*." : "";
            rules.Add(prefix + idn.GetAscii(line[prefix.Length..]).ToLowerInvariant());
        }
        return rules;
    }
}
