using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal static class Geography
{
    internal static NeighborhoodInputs Prepare(RunSnapshot run, ReportOptions options, bool replay,
        CancellationToken token, Func<IReadOnlyList<StoreSite>, double, string, bool, CancellationToken,
            (IReadOnlyList<NeighborhoodArea> Areas, string Note)>? discover = null)
    {
        if (options.Mode != LocationMode.Neighborhoods) return new() { Mode = options.Mode };
        var miles = options.Radius ?? run.DiscoveryRadiusMiles ?? 5;
        var count = options.LocationCount ?? run.LocationsPerArea ?? 3;
        if (!double.IsFinite(miles) || miles is <= 0 or > 100 || count is < 1 or > 100)
            throw new InvalidDataException("Invalid neighborhood settings in snapshot.");
        var overrides = options.Inventory == null && run.GeographyOverrides != null
            ? run.GeographyOverrides : NeighborhoodInputs.Read(options.Inventory);
        var note = run.GeographySource;
        var points = run.DiscoveredAreas;
        var savedRadius = run.DiscoveryRadiusMiles ?? 0;
        var refresh = options.Refresh || (!replay && (points == null || miles > savedRadius || options.Inventory != null));
        if (refresh)
        {
            var roster = NeighborhoodInputs.Merge(overrides, [], rosterOnly: true);
            var sites = StoreCoverage.Build(run, roster)
                .Where(s => s.Eligible && s.Latitude.HasValue && s.Longitude.HasValue).ToArray();
            if (sites.Length == 0)
            {
                points = null;
                note = "No eligible locations with coordinates. Check Store Coverage and crawl coverage.";
            }
            else
            {
                var cache = string.IsNullOrWhiteSpace(options.Cache)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "PageRank-Crawler", "geography") : Path.GetFullPath(options.Cache);
                var provider = discover ?? OvertureDiscovery.Discover;
                try
                {
                    var result = provider(sites, miles, cache, options.Refresh, token);
                    points = result.Areas.ToList();
                    note = result.Note;
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException
                    or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException)
                {
                    token.ThrowIfCancellationRequested();
                    // Never claim saved coverage for a larger search than the original.
                    var why = $"Map discovery unavailable ({ex.GetType().Name}). Retry with --refresh-geography.";
                    if (points != null && miles <= savedRadius)
                        note = $"{why} Reusing saved points. {note}";
                    else
                    {
                        points = null;
                        note = $"{why} Using only manual inputs. Coverage is incomplete.";
                    }
                }
            }
        }
        else if (points == null)
            note = "No map points saved. Using supplied points only. Run with --refresh-geography to discover neighborhoods.";
        else if (miles > savedRadius)
            throw new ArgumentException("The saved map covers a smaller radius. Use --refresh-geography to expand it.");

        if (replay && !refresh && options.Inventory != null && points != null)
            note += " Coverage reflects the saved location roster. Refresh geography if overrides change eligible locations.";
        var inputs = NeighborhoodInputs.Merge(overrides, points ?? []);
        inputs.ValidateTargets(run);
        if (!replay)
        {
            run.GeographyOverrides = overrides;
            run.GeographySource = note;
            run.DiscoveredAreas = points;
            run.DiscoveryRadiusMiles = miles;
            run.LocationsPerArea = count;
        }
        return inputs with
        {
            RadiusMiles = miles, LocationCount = count,
            DiscoveryNote = FormattableString.Invariant($"{miles} mi, up to {count} locations per area. {note}")
        };
    }
}
