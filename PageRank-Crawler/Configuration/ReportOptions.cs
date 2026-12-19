using System.Globalization;

namespace PageRank_Crawler.Configuration;

internal enum AnalysisProfile { Full, Standard, Quick }
internal enum LocationMode { Off, Cities, Neighborhoods }

internal sealed record ReportOptions(LocationMode Mode, string? Inventory = null, string? Csv = null,
    string? KeywordFile = null, double? Radius = null, int? LocationCount = null, bool Refresh = false,
    string? Cache = null, string? SearchPlan = null, string? Baseline = null, AnalysisProfile Profile = AnalysisProfile.Full)
{
    public static ReportOptions Parse(CrawlConfig config, string[] args, bool allowCsv = false)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            if (flag is not ("--profile" or "--locations" or "--neighborhoods" or "--keywords" or "--discovery-radius"
                    or "--locations-per-area" or "--refresh-geography" or "--search-plan" or "--baseline") && !(allowCsv && flag == "--csv"))
                throw new ArgumentException($"Unknown report option {flag}.");
            var value = "";
            if (flag != "--refresh-geography")
            {
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"{flag} requires a value.");
                value = args[i];
            }
            if (!flags.TryAdd(flag, value)) throw new ArgumentException($"Specify {flag} only once.");
        }

        var profile = (flags.GetValueOrDefault("--profile") ?? config.AnalysisProfile)?.Trim().ToLowerInvariant() switch
        {
            null or "full" => AnalysisProfile.Full,
            "standard" => AnalysisProfile.Standard,
            "quick" => AnalysisProfile.Quick,
            _ => throw new ArgumentException("Choose --profile quick, standard or full.")
        };
        var file = flags.GetValueOrDefault("--neighborhoods");
        var selected = flags.GetValueOrDefault("--locations")
            ?? (file != null ? "neighborhoods" : config.LocationMode);
        var mode = selected?.Trim().ToLowerInvariant() switch
        {
            null or "" => string.IsNullOrWhiteSpace(config.NeighborhoodFile) ? LocationMode.Off : LocationMode.Neighborhoods,
            "off" => LocationMode.Off,
            "cities" => LocationMode.Cities,
            "neighborhoods" => LocationMode.Neighborhoods,
            _ => throw new ArgumentException("Choose --locations off, cities or neighborhoods.")
        };
        var refresh = flags.ContainsKey("--refresh-geography");
        double? radius = null;
        int? count = null;
        if (flags.TryGetValue("--discovery-radius", out var miles))
        {
            if (!double.TryParse(miles, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                || !double.IsFinite(n) || n <= 0 || n > 100)
                throw new ArgumentException("--discovery-radius must be greater than 0 and at most 100 miles.");
            radius = n;
        }
        if (flags.TryGetValue("--locations-per-area", out var limit))
        {
            if (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 100)
                throw new ArgumentException("--locations-per-area must be an integer from 1 to 100.");
            count = n;
        }
        if (mode != LocationMode.Neighborhoods && (file != null || radius != null || count != null || refresh))
            throw new ArgumentException("Use --locations neighborhoods for neighborhood options.");
        var inventory = mode == LocationMode.Neighborhoods ? file ?? config.NeighborhoodFile : null;
        var keywordPath = flags.GetValueOrDefault("--keywords");
        if (keywordPath != null && !File.Exists(keywordPath))
            throw new FileNotFoundException($"Keyword file not found: {keywordPath}", keywordPath);
        return new(mode, inventory, flags.GetValueOrDefault("--csv"), keywordPath, radius, count, refresh, config.GeographyCache,
            flags.GetValueOrDefault("--search-plan"), flags.GetValueOrDefault("--baseline"), profile);
    }

    public string ReplayFlags => $"--profile {Profile.ToString().ToLowerInvariant()}"
        + $" --locations {Mode.ToString().ToLowerInvariant()}"
        + (Inventory == null ? "" : $" --neighborhoods \"{Inventory}\"")
        + (Radius == null ? "" : FormattableString.Invariant($" --discovery-radius {Radius}"))
        + (LocationCount == null ? "" : $" --locations-per-area {LocationCount}")
        + (SearchPlan == null ? "" : $" --search-plan \"{SearchPlan}\"")
        + (Baseline == null ? "" : $" --baseline \"{Baseline}\"")
        + (Refresh ? " --refresh-geography" : "");
}
