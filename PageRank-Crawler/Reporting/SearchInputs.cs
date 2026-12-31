using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Reporting;

internal sealed record SearchInputs
{
    internal AnalysisProfile Profile { get; init; } = AnalysisProfile.Full;
    public string[] Brands { get; init; } = [];
    public string[] AmbiguousBrands { get; init; } = [];
    public Dictionary<string,string> Targets { get; init; } = [];
    public Dictionary<string,string> Redirects { get; init; } = [];
    public string[] PriorityUrls { get; init; } = [];
    public DemandExport[] DemandExports { get; init; } = [];
    internal DemandSample[] Demand { get; init; } = [];
    internal RunSnapshot? Baseline { get; init; }

    internal static SearchInputs Load(ReportOptions options, RunSnapshot run)
    {
        var plan = new SearchInputs();
        if (options.SearchPlan != null)
        {
            using var stream = File.OpenRead(options.SearchPlan);
            try
            {
                plan = JsonSerializer.Deserialize<SearchInputs>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                    AllowDuplicateProperties = false
                }) ?? throw new InvalidDataException("Empty search plan.");
            }
            catch (JsonException ex) { throw new InvalidDataException("Invalid search plan JSON.", ex); }
        }
        plan = plan with { Profile = options.Profile };
        var baseline = options.Baseline == null ? null : RunSnapshotStore.Load(options.Baseline, hydrateEvidence: false);
        if (baseline != null && (!Uri.TryCreate(baseline.StartUrl, UriKind.Absolute, out var origin)
            || origin.Scheme is not ("https" or "http") || baseline.Pages.Count == 0))
            throw new InvalidDataException("Use a production crawl snapshot as the launch baseline.");
        if (plan.Brands == null || plan.AmbiguousBrands == null || plan.Targets == null ||
            plan.Redirects == null || plan.PriorityUrls == null ||
            plan.Brands.Concat(plan.AmbiguousBrands).Concat(plan.Targets.Keys)
                .Any(x => string.IsNullOrWhiteSpace(x) || LocalKeywords.Words(x).Length == 0) ||
            plan.Targets.Keys.DistinctBy(LocalKeywords.Words).Count() != plan.Targets.Count)
            throw new InvalidDataException("Supply nonempty brand phrases and distinct query targets.");
        bool OnSite(string? url, RunSnapshot site) => !string.IsNullOrWhiteSpace(url) &&
            !url.Contains('#') && NeighborhoodInputs.Internal(site, url);
        if (plan.PriorityUrls.Any(url => !OnSite(url, run)) ||
            plan.Redirects.Keys.Any(url => !OnSite(url, baseline ?? run)) ||
            plan.Redirects.Values.Concat(plan.Targets.Values).Any(url =>
                !OnSite(url, run) && (baseline == null || !OnSite(url, baseline))))
            throw new InvalidDataException("Use internal HTTP(S) URLs. Priority stores must be on the tested host and old URLs on the baseline host.");
        plan = plan with { Baseline = baseline };
        return options.SearchPlan == null ? plan : plan with
        {
            Demand = DemandImport.Read(plan, Path.GetDirectoryName(Path.GetFullPath(options.SearchPlan))!, run)
        };
    }
}
