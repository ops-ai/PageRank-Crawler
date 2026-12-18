using System.Text.Json;
using System.Text.Json.Serialization;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Serp;

internal sealed record Market(string Location, string Target, string[] LocalTerms);
internal sealed record Plan(string[] Keywords, Market[] Locations, string[]? OwnDomains = null,
    string[]? Directories = null, string[]? StoreTypes = null)
{
    public int Count => Keywords.Length * Locations.Length;

    public void Validate()
    {
        static bool Valid(string[]? items) => items is { Length: > 0 } &&
            items.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 200 && x.Trim() == x && !x.Any(char.IsControl)) &&
            items.Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Length;

        if (!Valid(Keywords) || Locations is not { Length: > 0 } || Locations.Any(m => m is null ||
            !Valid(m.LocalTerms) || PublicWeb.Clean(m.Target) != m.Target || m.Target is null) ||
            !Valid(Locations.Select(m => m.Location).ToArray()) || (long)Keywords.Length * Locations.Length > 40)
            throw new InvalidDataException("Use distinct keywords and locations, localTerms and canonical public targets (no query or fragment). Maximum 40 searches.");
        foreach (var domains in new[] { OwnDomains, Directories })
            if (domains != null && (!Valid(domains) || domains.Any(d => Uri.CheckHostName(d) != UriHostNameType.Dns || PublicWeb.Clean($"https://{d}/") != $"https://{d}/")))
                throw new InvalidDataException("Use lowercase public domain names.");
        if (Locations.Any(m => Comparison.Excluded(this, m.Target) != null))
            throw new InvalidDataException("Designate public store landing pages only.");
        if (StoreTypes != null && !Valid(StoreTypes)) throw new InvalidDataException("Invalid storeTypes.");
    }
}

internal sealed record Organic(int Position, string? Url, string Title);
internal sealed record Search(string Location, string Keyword, DateTimeOffset RequestedUtc, string Status,
    Organic[] Results, string? ProcessedAt = null, string? ResolvedLocation = null);

internal sealed record OrganicRun(Plan Plan, int Budget)
{
    public string Source => "SerpApi / Google / mobile / US / en / first page";
    public List<Search> Searches { get; init; } = [];
    public Dictionary<string, Landing> Pages { get; init; } = new(StringComparer.Ordinal);
}

internal static class SerpCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private static T Load<T>(string path)
    {
        using var file = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(file, Json) ?? throw new InvalidDataException("Empty JSON.");
    }

    internal static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        if (args is ["plan", var file])
        {
            var plan = Load<Plan>(file);
            plan.Validate();
            Console.WriteLine($"{plan.Locations.Length} locations × {plan.Keywords.Length} keywords = {plan.Count} mobile searches. Offline preview.");
            return 0;
        }
        if (args is ["replay", _, ..] && args.Length <= 3)
        {
            var run = Load<OrganicRun>(Path.Combine(args[1], "organic-run.json"));
            run.Plan.Validate();
            OrganicReport.Write(run, args[1], args.Length == 3 ? RunSnapshotStore.Load(args[2]) : null, token);
            return 0;
        }
        if (args is not ["collect", var config, var directory, "--budget", var number] ||
            !int.TryParse(number, out var budget) || budget is < 0 or > 40)
            throw new InvalidDataException("Use serp plan <config>, serp replay <dir> [snapshot.json] or serp collect <config> <dir> --budget <0-40>.");

        using var api = PublicWeb.Client();
        using var pages = PublicWeb.Client();
        return await Collect(Load<Plan>(config), directory, budget, api, new LandingFetcher(pages),
            () => Environment.GetEnvironmentVariable("SERPAPI_API_KEY"), token);
    }

    internal static async Task<int> Collect(Plan plan, string directory, int budget, HttpClient api,
        LandingFetcher fetcher, Func<string?> getKey, CancellationToken token)
    {
        plan.Validate();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "organic-run.json");
        using var lease = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var run = File.Exists(path) ? Load<OrganicRun>(path) : new OrganicRun(plan, budget);
        if (JsonSerializer.Serialize(run.Plan) != JsonSerializer.Serialize(plan))
            throw new InvalidDataException("Plan changed. Use a new run directory.");
        var pending = (from m in plan.Locations from q in plan.Keywords
                       where !run.Searches.Any(s => s.Location == m.Location && s.Keyword == q)
                       select (m.Location, Keyword: q)).ToArray();
        if (pending.Length > budget || run.Searches.Count + pending.Length > run.Budget)
            throw new InvalidDataException($"Need {pending.Length} searches. Budget exceeded before collection.");
        var key = pending.Length > 0 ? getKey() : null;
        if (pending.Length > 0 && string.IsNullOrWhiteSpace(key))
            throw new InvalidDataException("Set SERPAPI_API_KEY for collection.");

        void Save()
        {
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = File.Create(temp))
                {
                    JsonSerializer.Serialize(stream, run, Json);
                    stream.Flush(true);
                }
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }

        foreach (var (location, keyword) in pending)
        {
            token.ThrowIfCancellationRequested();
            var request = new Search(location, keyword, DateTimeOffset.UtcNow, "Interrupted or unknown", []);
            run.Searches.Add(request);
            Save(); // An interrupted attempt still consumes its slot.
            var search = await SerpApi.FirstPage(api, key!, request, token);
            run.Searches[^1] = search;
            Save();
            if (search.Status != "Success") break;
        }

        foreach (var url in Comparison.Candidates(run))
        {
            token.ThrowIfCancellationRequested();
            if (run.Pages.ContainsKey(url)) continue;
            await fetcher.Fetch(url, run, Save, token);
        }
        OrganicReport.Write(run, directory, null, token);
        Console.WriteLine($"{run.Searches.Count}/{plan.Count} searches reserved, {run.Searches.Count(s => s.Status == "Success")} successful. See organic.xlsx.");
        return run.Searches.Count == plan.Count && run.Searches.All(s => s.Status == "Success") ? 0 : 2;
    }
}
