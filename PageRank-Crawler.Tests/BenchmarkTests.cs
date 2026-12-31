using System.Security.Cryptography;
using System.Text.Json;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Benchmark;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class BenchmarkTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("link-benchmark-");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private const string Primary = "news.example";
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static SnapshotLink Link(string from, string to, string region = "main") =>
        new() { From = from, To = to, Region = region };

    private static RunSnapshot Site(int day, string host = Primary)
    {
        var home = $"https://{host}/";
        var run = new RunSnapshot { StartUrl = home, Host = host, CrawledAt = Epoch.AddDays(day) };
        run.Pages.Add(new() { Url = home, StatusCode = 200, Indexable = true });
        for (var i = 0; i < 6; i++)
        {
            var section = home + i + "/";
            foreach (var suffix in "ABCD")
            {
                var url = section + suffix;
                run.Pages.Add(new() { Url = url, Title = $"Topic{i} Protocol{i}", StatusCode = 200, Indexable = true });
                run.Links.Add(Link(home, url, "nav"));
            }
            run.Links.Add(Link(section + "A", section + "B"));
            run.Links.Add(Link(section + "B", section + "C"));
            run.Links.Add(Link(section + "D", section + "B"));
        }
        foreach (var page in run.Pages)
        {
            page.LinkExtractionLimitReached = false;
            page.OutboundLinks = run.Links.Count(l => l.From == page.Url);
        }
        return run;
    }

    private static RunSnapshot SiteWithAdditions(int day, string source)
    {
        var run = Site(day);
        for (var i = 0; i < 6; i++)
        {
            var section = run.StartUrl + i + "/";
            var from = section + source;
            run.Links.Add(Link(from, section + "C"));
            run.Pages.Single(p => p.Url == from).OutboundLinks++;
        }
        return run;
    }

    private string Save(string name, object value)
    {
        var path = Path.Combine(directory.FullName, name + ".json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, Options));
        return path;
    }

    private BenchmarkReport Evaluate(params object[] pairs) =>
        BenchmarkCommand.Evaluate(Save("manifest", new { pairs }), CancellationToken.None);

    [Fact]
    public void Leaky_control_inflates_precision_but_future_edges_never_change_rank_order()
    {
        var first = Site(0);
        var earlier = Save("first", first);
        var later = Save("second", Site(10));
        var pair = new { split = "temporal", earlier, later };
        var initial = Assert.Single(Evaluate(pair).Pairs);
        var baseline = initial.Rankings.Single(r => r.Model == LinkRankings.Baseline);
        var workbook = AuthoritySimulation.Build(first, new SearchInputs());
        Assert.Equal(workbook.Effects.Where(e => e.Scenario != "Single" && e.Candidate.Edit.Action == "add")
            .Select(e => (e.Candidate.Edit.From, e.Candidate.Edit.To)), baseline.Rows.Select(r => (r.From, r.To)));

        // Plant future links outside the frozen top 25. A deliberately
        // leaky evaluator reads labels before sorting and scores a perfect 10.
        var future = Site(10);
        var planted = baseline.Rows.Skip(25).Take(10).ToArray();
        foreach (var row in planted)
        {
            future.Links.Add(Link(row.From, row.To));
            future.Pages.Single(p => p.Url == row.From).OutboundLinks++;
        }
        Save("second", future);
        var changed = Assert.Single(Evaluate(pair).Pairs);
        var leaky = changed.Outcomes.OrderByDescending(o => o.Crawl == "added").Take(10);
        Assert.Equal(10, leaky.Count(o => o.Crawl == "added"));
        Assert.All(changed.Metrics.Where(m => m.Model == LinkRankings.Baseline), m => Assert.Equal(0, m.PrecisionAtK));
        Assert.Equal(4, changed.Rankings.Length);
        foreach (var rank in changed.Rankings)
            Assert.Equal(initial.Rankings.Single(r => r.Model == rank.Model).Rows, rank.Rows);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(earlier))), changed.Earlier.Sha256);
    }

    [Fact]
    public void Missing_later_target_does_not_backfill_or_imply_editor_rejection()
    {
        var earlier = Save("first", Site(0));
        var later = Save("second", Site(12));
        var initial = Assert.Single(Evaluate(new { split = "temporal", earlier, later }).Pairs);
        var top = initial.Rankings.Single(r => r.Model == LinkRankings.Baseline).Rows[0];
        var changed = Site(12);
        changed.Pages.RemoveAll(p => p.Url == top.To);
        changed.Links.Add(Link(top.From, top.To));
        changed.Pages.Single(p => p.Url == top.From).OutboundLinks++;
        Save("second", changed);
        var result = Evaluate(new { split = "temporal", earlier, later });
        var pair = Assert.Single(result.Pairs);
        var metric = pair.Metrics.Single(m => m.Model == LinkRankings.Baseline && m.K == 10);
        Assert.Equal(10, metric.Returned);
        Assert.True(metric.Unknown > 0);
        Assert.Equal(10 - metric.Unknown, metric.Observed);
        Assert.Null(metric.PrecisionAtK);
        Assert.Null(metric.EditorFalsePositives);
        Assert.Equal(0, metric.Added);
        Assert.Equal("unknown", pair.Outcomes.Single(o => o.From == top.From && o.To == top.To).Crawl);
        Assert.Contains("Incomplete observations", pair.Blockers);
        Assert.All(result.Comparisons, c => Assert.False(c.MeetsThreshold));
    }

    [Fact]
    public void Explicit_review_is_separate_from_organic_and_crawl_signals()
    {
        var first = Site(0);
        var earlier = Save("first", first);
        var later = Save("second", Site(10));
        var original = Assert.Single(Evaluate(new { split = "temporal", earlier, later }).Pairs);
        var top = original.Outcomes[0];
        first.Pages.Single(p => p.Url == top.To).HasSearchPerformanceRow = true;
        first.Pages.Single(p => p.Url == top.To).Impressions = 100000;
        first.Pages.AddRange(Site(0, "other.example").Pages);
        first.Links.AddRange(Site(0, "other.example").Links);
        Save("first", first);
        var future = Site(10);
        future.Links.Add(Link(top.From, top.To));
        future.Pages.Single(p => p.Url == top.From).OutboundLinks++;
        Save("second", future);
        var review = new Review(top.From, top.To, "reject");
        var result = Evaluate(new { split = "temporal", earlier, later, reviews = new[] { review },
            compromised = "Content release" });
        var pair = Assert.Single(result.Pairs);
        Assert.Contains("Compromised interval", pair.Blockers);
        foreach (var rank in pair.Rankings)
            Assert.Equal(original.Rankings.Single(r => r.Model == rank.Model).Rows, rank.Rows);
        var metric = pair.Metrics.Single(m => m.Model == LinkRankings.Baseline && m.K == 10);
        Assert.Equal(1, metric.EditorFalsePositives);
        Assert.Equal(0.1, metric.PrecisionAtK);
        Assert.Equal(0.0179, metric.ObservedWilson95!.Lower, 4);
        Assert.Throws<InvalidDataException>(() => Evaluate(new { split = "temporal", earlier, later,
            reviews = new[] { review, review } }));
    }

    [Fact]
    public void Rejects_future_features_overlaps_and_site_aliases()
    {
        var earlier = Save("earlier", Site(0));
        var later = Save("later", Site(10));
        var pair = new { split = "temporal", earlier, later };
        Assert.Throws<InvalidDataException>(() => Evaluate(new { split = "temporal", earlier = later, later = earlier }));
        Assert.Throws<InvalidDataException>(() => Evaluate(new { split = "temporal", earlier, later = earlier }));
        Assert.Throws<InvalidDataException>(() => Evaluate(pair, pair));
        var other = Save("other", Site(20, "blog.news.example"));
        Assert.Throws<InvalidDataException>(() => Evaluate(new { split = "temporal", earlier, later = other }));
        Assert.Throws<InvalidDataException>(() => Evaluate(pair, new { split = "site", earlier = other,
            later = Save("end", Site(30, "blog.news.example")) }));
        Assert.Throws<JsonException>(() => Evaluate(new { split = "site", earlier, later, training = later }));
    }

    [Fact]
    public void Independent_holdout_and_adjacent_windows_report_stability_without_qualifying_empty_outcomes()
    {
        var earlier = Save("first", Site(0));
        var later = Save("second", Site(8));
        var one = new { split = "temporal", earlier, later };
        var two = new { split = "temporal", earlier = later, later = Save("third", Site(18)) };
        var site = new { split = "site", earlier = Save("hold", Site(0, "reserve.example")),
            later = Save("holdend", Site(9, "reserve.example")) };
        var standalone = Assert.Single(Evaluate(site).Pairs);
        var result = Evaluate(one, two, site);
        Assert.All(result.Pairs[0].Metrics, m => Assert.Null(m.Stability));
        Assert.All(result.Pairs[1].Metrics, m => Assert.Equal(1, m.Stability));
        Assert.All(result.Pairs[2].Metrics, m => Assert.Null(m.Stability));
        foreach (var rank in result.Pairs[2].Rankings)
            Assert.Equal(standalone.Rankings.Single(r => r.Model == rank.Model).Rows, rank.Rows);
        Assert.Empty(result.CandidatesForHumanReview);
        Assert.Contains("Insufficient evidence", result.Decision);
        Assert.All(result.Comparisons, c => Assert.False(c.Sufficient));
    }

    [Fact]
    public async Task Command_handles_sparse_history_and_never_overwrites_inputs()
    {
        var sparse = Site(0);
        sparse.Links.Clear();
        var earlier = Save("a", sparse);
        var later = Save("b", Site(2));
        var path = Save("run", new { pairs = new[] { new { split = "temporal", earlier = "a.json", later } } });
        var output = Path.Combine(directory.FullName, "new.json");
        var original = File.ReadAllBytes(earlier);
        Assert.Equal(0, await Program.DispatchAsync(["benchmark", path, output], CancellationToken.None));
        var result = JsonSerializer.Deserialize<BenchmarkReport>(File.ReadAllBytes(output), Options)!;
        Assert.All(Assert.Single(result.Pairs).Metrics, m => Assert.Null(m.PrecisionAtK));
        Assert.Throws<IOException>(() => BenchmarkCommand.Run([path, earlier], CancellationToken.None));
        Assert.Equal(original, File.ReadAllBytes(earlier));
    }

    [Fact]
    public void Five_points_is_inclusive_and_a_single_coverage_regression_blocks_the_split()
    {
        const string model = LinkRankings.PredictionModel;
        var first = Site(0);
        var second = SiteWithAdditions(10, "A");
        var third = SiteWithAdditions(20, "D");
        var middle = Save("b", second);
        var report = Evaluate(new { split = "temporal", earlier = Save("a", first), later = middle },
            new { split = "temporal", earlier = middle, later = Save("c", third) });
        Assert.All(report.Pairs, p => Assert.Empty(p.Blockers));
        Assert.Empty(report.CandidatesForHumanReview); // no site holdout
        Assert.Contains(report.Comparisons, c => c.Model == model && c.Split == "temporal" && c.Sufficient);

        // Isolate the arithmetic boundary using a net one extra hit in twenty.
        Evaluation Window(Evaluation input, int hits, double coverage) => input with
        {
            Metrics = input.Metrics.Select(m => m.K == 10
                ? m with { Added = m.Model == model ? hits : 0, PrecisionAtK = m.Model == model ? hits / 10d : 0,
                    TargetCoverage = m.Model == model ? coverage : 0.5 }
                : m).ToArray()
        };
        var start = Window(report.Pairs[0], 1, 0.8);
        var end = Window(report.Pairs[1], 0, 0.5);
        var exact = Comparison.Compare([start, end], model, "temporal", 10);
        Assert.Equal(5, exact.GainPercentagePoints);
        Assert.True(exact.MeetsThreshold);
        Assert.False(Comparison.Compare([start, Window(end, 0, 0.4)], model, "temporal", 10).MeetsThreshold);
        Assert.False(Comparison.Compare([Window(start, 0, 0.8), end], model, "temporal", 10).MeetsThreshold);
    }

    [Fact]
    public void Only_followed_main_placements_count_and_a_short_preview_cannot_qualify()
    {
        var first = Site(0);
        var last = Site(1);
        foreach (var page in first.Pages.Concat(last.Pages))
        {
            page.Indexable = false;
            page.IndexableReason = "noindex";
        }
        var earlier = Save("preview-a", first);
        var later = Save("preview-b", last);
        var pair = new { split = "site", earlier, later };
        var ordered = Assert.Single(Evaluate(pair).Pairs).Outcomes;
        var nav = ordered[0];
        var nofollow = ordered[1];
        last.Links.Add(Link(nav.From, nav.To, "nav"));
        last.Links.Add(new() { From = nofollow.From, To = nofollow.To, Region = "main", Nofollow = true });
        foreach (var page in last.Pages) page.OutboundLinks = last.Links.Count(l => l.From == page.Url);
        Save("preview-b", last);
        var evaluated = Assert.Single(Evaluate(pair).Pairs);
        Assert.All(evaluated.Outcomes, o => Assert.Equal("not-seen", o.Crawl));
        Assert.Contains("Noindex preview", evaluated.Blockers);
        Assert.Contains("Less than seven days", evaluated.Blockers);
    }

    [Fact]
    public void Followed_navigation_and_nofollow_main_for_one_target_are_unknown()
    {
        var first = Site(0);
        var last = Site(10);
        var rows = LinkRankings.Fit(first).Orders.Single(r => r.Model == LinkRankings.Baseline).Rows;
        var top = rows[0];
        // Legacy crawls combined the strongest region (nofollow main) with
        // follow evidence from navigation. Preserve that saved shape even
        // when the current extractor keeps the followed region instead.
        last.Links.Add(new SnapshotLink
        {
            From = top.From, To = top.To, Count = 2, Region = "main", Nofollow = false, Weight = 1
        });
        foreach (var row in rows.Skip(1).Take(5)) last.Links.Add(Link(row.From, row.To));
        foreach (var page in last.Pages) page.OutboundLinks = last.Links.Count(l => l.From == page.Url);

        var later = Save("last", last);
        var mixed = Assert.Single(BenchmarkSnapshot.Load(later).Run.Links, l => l.From == top.From && l.To == top.To);
        Assert.Equal(2, mixed.Count);
        Assert.Equal("main", mixed.Region);
        Assert.False(mixed.Nofollow);
        var result = Evaluate(new { split = "temporal", earlier = Save("first", first), later });
        var pair = Assert.Single(result.Pairs);
        Assert.Equal("unknown", pair.Outcomes.Single(o => o.From == top.From && o.To == top.To).Crawl);
        var metric = pair.Metrics.Single(m => m.Model == LinkRankings.Baseline && m.K == 10);
        Assert.Equal(5, metric.Added);
        Assert.Equal(1, metric.Unknown);
        Assert.Null(metric.PrecisionAtK);
        Assert.Equal("Incomplete observations", Assert.Single(pair.Blockers));
        Assert.All(result.Comparisons, c => Assert.False(c.MeetsThreshold));
    }

    [Fact]
    public void Followed_navigation_retained_for_mixed_placements_is_not_an_editorial_addition()
    {
        var first = Site(0);
        var last = Site(10);
        var top = LinkRankings.Fit(first).Orders.Single(r => r.Model == LinkRankings.Baseline).Rows[0];
        // Newer snapshots retain the followed navigation placement.
        last.Links.Add(new SnapshotLink
        {
            From = top.From, To = top.To, Count = 2, Region = "nav", Nofollow = false, Weight = 0.4
        });
        last.Pages.Single(p => p.Url == top.From).OutboundLinks++;

        var result = Evaluate(new { split = "temporal", earlier = Save("first", first), later = Save("last", last) });
        var pair = Assert.Single(result.Pairs);
        Assert.Equal("not-seen", pair.Outcomes.Single(o => o.From == top.From && o.To == top.To).Crawl);
        var metric = pair.Metrics.Single(m => m.Model == LinkRankings.Baseline && m.K == 10);
        Assert.Equal(0, metric.Added);
        Assert.Equal(0, metric.Unknown);
        Assert.Equal(0, metric.PrecisionAtK);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Extraction_cap_in_either_capture_blocks_apparent_additions_and_absences(bool earlierCapped)
    {
        var first = Site(0);
        var last = Site(10);
        var top = LinkRankings.Fit(first).Orders.Single(r => r.Model == LinkRankings.Baseline).Rows[0];
        var source = (earlierCapped ? first : last).Pages.Single(p => p.Url == top.From);
        source.LinkExtractionLimitReached = true;
        Assert.True(source.OutboundLinks < 2000);
        if (earlierCapped)
        {
            last.Links.Add(Link(top.From, top.To));
            last.Pages.Single(p => p.Url == top.From).OutboundLinks++;
        }

        var result = Evaluate(new { split = "temporal", earlier = Save("first", first), later = Save("last", last) });
        var pair = Assert.Single(result.Pairs);
        var outcome = pair.Outcomes.Single(o => o.From == top.From && o.To == top.To);
        Assert.Equal("unknown", outcome.Crawl);
        Assert.False(outcome.Provisional);
        Assert.Contains("Incomplete observations", pair.Blockers);
        Assert.Null(pair.Metrics.Single(m => m.Model == LinkRankings.Baseline && m.K == 10).PrecisionAtK);
    }

    [Fact]
    public void Legacy_link_capture_without_a_limit_marker_is_provisional_even_with_positive_outcomes()
    {
        var first = Site(0);
        var next = SiteWithAdditions(10, "A");
        var last = SiteWithAdditions(20, "D");
        var earlier = Save("first", first);
        var middle = Save("next", next);
        var one = new { split = "temporal", earlier, later = middle };
        var two = new { split = "temporal", earlier = middle, later = Save("last", last) };
        var known = Evaluate(one, two);
        Assert.All(known.Comparisons.Where(c => c.Split == "temporal"), c => Assert.True(c.Sufficient));

        foreach (var page in next.Pages) page.LinkExtractionLimitReached = null;
        File.WriteAllBytes(middle, JsonSerializer.SerializeToUtf8Bytes(next, new JsonSerializerOptions(Options)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        }));
        var legacy = Evaluate(one, two);
        Assert.All(legacy.Pairs, pair =>
        {
            Assert.All(pair.Outcomes, outcome => Assert.True(outcome.Provisional));
            Assert.Contains(pair.Outcomes, o => o.Crawl == "added");
            Assert.Contains("Provisional observations", Assert.Single(pair.Blockers));
        });
        Assert.All(legacy.Comparisons, c => Assert.False(c.Sufficient));
    }

    [Fact]
    public void Compact_snapshot_load_keeps_sidecar_passages_for_link_candidates()
    {
        const string root = "https://preview.example.org/";
        const string sdk = root + "SDKs";
        const string guide = root + "feature-flags";
        var runDirectory = Path.Combine(directory.FullName, "compact-run");
        Directory.CreateDirectory(runDirectory);
        var source = new SnapshotPage
        {
            Url = sdk,
            Title = "Native SDKs",
            StatusCode = 200,
            Indexable = true,
            Document = new() { Rendered = new() { Regions = [new("main", "Use feature flags in your application")] } }
        };
        PageRank_Crawler.Crawling.PageSpillStore.Write(runDirectory, source);
        source.Document = null;
        var snapshot = new RunSnapshot
        {
            StartUrl = root,
            Host = "preview.example.org",
            CrawledAt = Epoch,
            Pages =
            [
                new() { Url = root, Title = "Toggly", StatusCode = 200, Indexable = true, LinkExtractionLimitReached = false, OutboundLinks = 2 },
                source,
                new() { Url = guide, Title = "Feature Flags - Toggly", StatusCode = 200, Indexable = true, LinkExtractionLimitReached = false }
            ],
            Links =
            [
                new() { From = root, To = sdk, Region = "main", Weight = 1 },
                new() { From = root, To = guide, Region = "main", Weight = 1 }
            ],
            KeywordHits =
            [
                new() { Keyword = "feature flags", Url = sdk, BodyCount = 8 },
                new() { Keyword = "feature flags", Url = guide, TitleHits = 1 }
            ]
        };
        source.LinkExtractionLimitReached = false;
        source.OutboundLinks = 0;
        snapshot.Pages[2].OutboundLinks = 0;
        var path = Path.Combine(runDirectory, "snapshot.json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(snapshot, Options));

        var loaded = BenchmarkSnapshot.Load(path);
        Assert.Equal(runDirectory, loaded.Run.EvidenceDirectory);
        Assert.Null(loaded.Run.Pages.Single(page => page.Url == sdk).Document);
        var candidate = Assert.Single(AuthoritySimulation.Build(loaded.Run, new SearchInputs
        {
            Targets = new() { ["feature flags"] = guide },
            Brands = ["Toggly"]
        }).Candidates.Adds, add => add.Edit.From == sdk);
        Assert.Equal(guide, candidate.Edit.To);
        Assert.Contains("main", candidate.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => directory.Delete(true);
}
