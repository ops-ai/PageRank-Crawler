namespace PageRank_Crawler.Configuration;

internal enum LocationMode { Off, Cities, Neighborhoods }

internal sealed record ReportOptions(LocationMode Mode, string? Inventory = null, string? Csv = null)
{
    public static ReportOptions Parse(CrawlConfig config, string[] args, bool allowCsv = false)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            var flag = args[i];
            if (flag is not ("--locations" or "--neighborhoods") && !(allowCsv && flag == "--csv"))
                throw new ArgumentException($"Unknown report option {flag}.");
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{flag} requires a value.");
            if (!flags.TryAdd(flag, args[i + 1]))
                throw new ArgumentException($"Specify {flag} only once.");
        }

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
        if (file != null && mode != LocationMode.Neighborhoods)
            throw new ArgumentException("--neighborhoods <file> requires neighborhood mode.");
        var inventory = mode == LocationMode.Neighborhoods ? file ?? config.NeighborhoodFile : null;
        if (mode == LocationMode.Neighborhoods && string.IsNullOrWhiteSpace(inventory))
            throw new ArgumentException("Supply --neighborhoods <file> or configure Crawl:NeighborhoodFile.");
        return new(mode, inventory, flags.GetValueOrDefault("--csv"));
    }

    public string ReplayFlags => Inventory == null
        ? $"--locations {Mode.ToString().ToLowerInvariant()}"
        : $"--neighborhoods \"{Inventory}\"";
}
