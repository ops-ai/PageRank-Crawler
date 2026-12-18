using System.Globalization;
using System.Net;

namespace PageRank_Crawler.Analysis;

internal static class DomainNames
{
    private static readonly Lazy<(HashSet<string> All, HashSet<string> Registry)> Rules = new(ReadRules);

    internal static string? Registrable(string host) => Registrable(host, Rules.Value.All);

    internal static string? RegistrationDomain(string host) => Registrable(host, Rules.Value.Registry);

    private static string? Registrable(string host, HashSet<string> rules)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out _)) return null;
        string[] labels;
        try { labels = new IdnMapping().GetAscii(host.TrimEnd('.')).ToLowerInvariant().Split('.'); }
        catch (ArgumentException) { return null; }
        var suffixLength = 1;
        for (var i = 0; i < labels.Length; i++)
        {
            var suffix = string.Join('.', labels, i, labels.Length - i);
            if (rules.Contains("!" + suffix)) { suffixLength = labels.Length - i - 1; break; }
            if (rules.Contains(suffix)) suffixLength = Math.Max(suffixLength, labels.Length - i);
            if (i > 0 && rules.Contains("*." + suffix)) suffixLength = Math.Max(suffixLength, labels.Length - i + 1);
        }
        return labels.Length <= suffixLength ? null : string.Join('.', labels, labels.Length - suffixLength - 1, suffixLength + 1);
    }

    private static (HashSet<string>, HashSet<string>) ReadRules()
    {
        using var stream = typeof(DomainNames).Assembly.GetManifestResourceStream("PublicSuffixList")!;
        using var reader = new StreamReader(stream);
        var registry = new HashSet<string>(StringComparer.Ordinal);
        bool privateSection = false;
        var idn = new IdnMapping();
        var rules = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Contains("===BEGIN PRIVATE DOMAINS===", StringComparison.Ordinal)) privateSection = true;
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var prefix = line.StartsWith('!') ? "!" : line.StartsWith("*.") ? "*." : "";
            var rule = prefix + idn.GetAscii(line[prefix.Length..]).ToLowerInvariant();
            rules.Add(rule);
            if (!privateSection) registry.Add(rule);
        }
        return (rules, registry);
    }
}
