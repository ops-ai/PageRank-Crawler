using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Crawling;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class LinkSimulationTests
{
    private const string Root = "https://preview.example.org/";
    private const string Sdk = Root + "SDKs";
    private const string Guide = Root + "feature-flags";
    private const string Learn = Root + "tutorial,a";
    private const string Topic = "feature flags";

    private static SnapshotPage Page(string url, string title = "") => new()
        { Url = url, Title = title, StatusCode = 200, Indexable = true, IndexablePageRank = 198.2 };
    private static SnapshotLink Edge(string from, string to, double weight = 1) =>
        new() { From = from, To = to, Region = "main", Weight = weight, AnchorText = "link" };

    private static RunSnapshot Site() => new()
    {
        StartUrl = Root, Host = "preview.example.org", CrawledAt = DateTimeOffset.UnixEpoch,
        Pages = [Page(Root, "Toggly"), Page(Sdk, "Native SDKs"), Page(Guide, "Feature Flags - Toggly"),
                 Page(Learn, "Learn feature flags")],
        Links = [Edge(Root, Sdk, .25), Edge(Root, Learn), Edge(Sdk, Learn), Edge(Sdk, Learn, .1)],
        KeywordHits = [new() { Keyword = Topic, Url = Sdk, BodyCount = 8 },
            new() { Keyword = "Feature-Flags", Url = Sdk, BodyCount = 8 },
            new() { Keyword = Topic, Url = Guide, TitleHits = 1 }]
    };

    private static SearchInputs Plan() => new() { Targets = new() { [Topic] = Guide }, Brands = ["Toggly"] };

    [Fact]
    public void Paired_models_match_clean_recomputation_and_leave_the_snapshot_untouched()
    {
        var run = Site();
        var saved = JsonSerializer.Serialize(run);
        var warnings = new List<string>();
        var edits = new[] { ("ADD", Sdk, Guide), ("add", Sdk, Guide), ("remove", Sdk, Learn) };
        var rows = WhatIfEngine.Apply(run, edits, warnings);
        Assert.Empty(warnings);
        var nodes = run.Pages.Select(p => p.Url).ToArray();
        var before = PageRankMath.Compute(nodes, [(Root, Sdk, .25), (Root, Learn, 1d), (Sdk, Learn, 1d)]);
        var after = PageRankMath.Compute(nodes, [(Root, Sdk, .25), (Root, Learn, 1d), (Sdk, Guide, 1d)]);
        foreach (var row in rows)
        {
            Assert.Equal(before[row.Url], row.Before, 13);
            Assert.Equal(after[row.Url], row.After, 13);
        }
        Assert.Equal(2, rows.Single(r => r.Url == Guide).DepthAfter);
        var reversed = WhatIfEngine.Apply(run, edits.Reverse(), warnings);
        Assert.Equal(rows.Select(r => r.Delta), reversed.Select(r => r.Delta));
        var effects = AuthoritySimulation.Build(run, Plan()).Effects;
        Assert.Contains(effects, e => e.Reached == 1 && e.Loss < 0 && e.LargestLoser.Length > 0);
        Assert.Contains(effects, e => e.Disconnected > 0);
        Assert.Equal(saved, JsonSerializer.Serialize(run));
    }

    [Fact]
    public void Conflicting_edits_and_nonexistent_pairs_never_perturb_the_base()
    {
        var warnings = new List<string>();
        var rows = WhatIfEngine.Apply(Site(), [("add", Sdk, Guide), ("remove", Sdk, Guide),
            ("remove", Guide, Learn), ("add", Sdk, Learn), ("add", Sdk, Sdk), ("bad", Sdk, Root)], warnings);
        Assert.Equal(5, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("conflicting"));
        Assert.All(rows, row => Assert.Equal(0, row.Delta));
    }

    [Fact]
    public void Only_reached_sources_can_propose_edits_and_anchor_context_is_preserved()
    {
        var run = Site();
        run.Pages.Add(Page(Root + "seed"));
        run.KeywordHits.Add(new() { Url = Root + "seed", Keyword = Topic, BodyCount = 80 });
        run.Pages[1].Document = new() { Rendered = new() { Regions = [new("main", "Use feature flags in your application")] } };
        var redirect = Page(Root + "old");
        redirect.StatusCode = 301;
        redirect.FinalUrl = Root;
        run.Pages.Add(redirect);
        run.StartUrl = redirect.Url;
        var result = AuthoritySimulation.Build(run, Plan());
        var edit = Assert.Single(result.Candidates.Adds, a => a.Edit.From == Sdk);
        Assert.Equal(Guide, edit.Edit.To);
        Assert.Equal(Topic, edit.Anchor);
        Assert.Contains("main", edit.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Candidates.Adds, e => e.Edit.From.EndsWith("seed"));
        Assert.Equal(1, result.Candidates.Weights[Guide]);
        run.StartUrl = Root + "missing";
        Assert.Empty(AuthoritySimulation.Build(run, Plan()).Effects);
    }

    [Fact]
    public void Repeated_newsletter_text_does_not_propose_a_site_wide_link()
    {
        var run = Site();
        run.Pages.Single(p => p.Url == Learn).Title = "Account tutorial";
        const string newsletter = "Get product updates, best practices and feature flag tips in your inbox.";
        run.Pages.Add(Page(Root + "contact"));
        run.Links.Add(Edge(Root, Root + "contact"));
        foreach (var page in run.Pages)
        {
            var regions = new List<NamedValue> { new("p", newsletter), new("main", page.Title + " " + newsletter) };
            if (page.Url == Sdk || page.Url.EndsWith("contact"))
                regions.Add(new("p", "Review the feature flag configuration for SDK integration."));
            page.Document = new() { Rendered = new() { Regions = regions } };
            run.KeywordHits.Add(new() { Url = page.Url, Keyword = "feature flag", BodyCount = 5 });
        }
        var inputs = Plan() with { Targets = new() { ["feature flag"] = Guide } };
        var candidate = Assert.Single(AuthoritySimulation.Build(run, inputs).Candidates.Adds);
        Assert.Equal(Sdk, candidate.Edit.From);
        Assert.Contains("configuration", candidate.Evidence);
    }

    [Fact]
    public void Compact_sidecars_still_supply_passage_evidence_for_link_candidates()
    {
        var run = Site();
        run.Pages[1].Document = new() { Rendered = new() { Regions = [new("main", "Use feature flags in your application")] } };
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            PageSpillStore.Write(folder.FullName, run.Pages[1]);
            run.Pages[1].Document = null;
            run.EvidenceDirectory = folder.FullName;
            var candidate = Assert.Single(AuthoritySimulation.Build(run, Plan()).Candidates.Adds, a => a.Edit.From == Sdk);
            Assert.Equal(Guide, candidate.Edit.To);
            Assert.Contains("main", candidate.Evidence, StringComparison.OrdinalIgnoreCase);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Preview_permits_same_path_canonicals_only_and_preserves_raw_flags()
    {
        var run = Site();
        foreach (var page in run.Pages)
        {
            page.Indexable = false;
            page.IndexableReason = page.MetaRobots = "noindex";
            page.Canonical = page.Url.Replace(Root, "https://live.example.org/");
        }
        var result = AuthoritySimulation.Build(run, Plan());
        Assert.True(result.Graph.Graph.Preview);
        Assert.Contains(result.Candidates.Adds, c => c.Edit.To == Guide);
        Assert.All(run.Pages, page => Assert.False(page.Indexable));
        run.Pages[2].Canonical += "-other";
        Assert.Empty(AuthoritySimulation.Build(run, Plan()).Candidates.Adds);
        run.Pages[2].Canonical = Guide;
        run.Pages[0].Indexable = true;
        run.Pages[0].MetaRobots = run.Pages[0].IndexableReason = run.Pages[0].Canonical = "";
        Assert.Empty(AuthoritySimulation.Build(run, Plan()).Candidates.Adds);
    }

    [Fact]
    public void Existing_aliases_nofollow_robots_errors_non_html_and_near_duplicates_block_recommendations()
    {
        Action<RunSnapshot>[] mutations =
        [
            s => s.Pages[1].XRobotsTag = "nofollow", s => s.Pages[2].StatusCode = 404,
            s => s.Pages[2].RobotsAllowed = false, s => s.Pages[2].Http = new() { MediaType = "application/pdf" },
            s => s.Pages[2].MetaRobots = "noindex", s => s.Pages[2].Error = "failed",
            s => s.Pages[2].GscOnly = true, s => s.Duplicates.Add(new() { Url = Learn, OtherUrl = Guide }),
            s => s.Links.Add(new() { From = Sdk, To = Guide, Nofollow = true }),
            s => { s.Pages.Add(new() { Url = Root + "old", FinalUrl = Guide, StatusCode = 301 });
                s.Links.Add(Edge(Sdk, Root + "old")); }
        ];
        foreach (var mutate in mutations)
        {
            var run = Site();
            mutate(run);
            Assert.DoesNotContain(AuthoritySimulation.Build(run, Plan()).Candidates.Adds, c => c.Edit.From == Sdk);
        }
    }

    [Fact]
    public void Shared_neighbors_and_titles_need_specific_terms_even_without_keywords()
    {
        var run = Site();
        run.KeywordHits.Clear();
        run.Pages[1].Title = "Feature flag SDK";
        run.Links.Add(Edge(Guide, Learn));
        var result = AuthoritySimulation.Build(run, new());
        Assert.Contains(result.Candidates.Adds, c => c.Edit.From == Sdk && c.Edit.To == Guide && c.Similarity > 0);
        run.Pages[1].Title = run.Pages[2].Title = "Learn more about our home page";
        Assert.Empty(AuthoritySimulation.Build(run, new()).Candidates.Adds);
    }

    [Fact]
    public void An_umbrella_topic_alone_cannot_connect_unrelated_platform_tutorials()
    {
        var run = Site();
        run.KeywordHits.Clear();
        run.Pages[1].Title = "Feature flags for SvelteKit";
        run.Pages[3].Title = "Feature flags for Flutter";
        Assert.DoesNotContain(AuthoritySimulation.Build(run, Plan()).Candidates.Adds,
            c => c.Edit.From == Learn && c.Edit.To == Sdk);
        run.Pages[3].Title = "Advanced SvelteKit feature flags";
        Assert.Contains(AuthoritySimulation.Build(run, Plan()).Candidates.Adds,
            c => c.Edit.From == Learn && c.Edit.To == Sdk);
    }

    [Fact]
    public void Generic_app_and_changelog_headings_cannot_connect_unrelated_subtopics()
    {
        var run = Site();
        const string mobile = Root + "mobile-apps", router = Root + "nextjs-app-router";
        const string sentry = Root + "changelog/sentry", rollout = Root + "changelog/rollout";
        const string flutter = Root + "flutter", tutorial = Root + "tutorial/flutter";
        run.Pages.AddRange([
            Page(mobile, "Feature flags for faster mobile apps and applications"),
            Page(router, "Faster feature flags in Next.js App Router applications"),
            Page(sentry, "Changelog - Auto Sentry integration"),
            Page(rollout, "Changelog - Auto progressive rollout"),
            Page(flutter, "Flutter SDK feature flags"), Page(tutorial, "Flutter feature flag tutorial")
        ]);
        foreach (var from in new[] { mobile, sentry, rollout, flutter }) run.Links.Add(Edge(Root, from));

        var adds = AuthoritySimulation.Build(run, Plan()).Candidates.Adds;
        Assert.DoesNotContain(adds, c => c.Edit.From == mobile && c.Edit.To == router);
        Assert.DoesNotContain(adds, c => c.Edit.From == sentry && c.Edit.To == rollout);
        Assert.DoesNotContain(adds, c => c.Edit.From == rollout && c.Edit.To == sentry);
        Assert.Contains(adds, c => c.Edit.From == flutter && c.Edit.To == tutorial);
        Assert.Contains(adds, c => c.Edit.From == Sdk && c.Edit.To == Guide);

        run.Pages.Single(p => p.Url == mobile).Document =
            new() { Rendered = new() { Regions = [new("main", "Find this in the app changelog.")] } };
        var inputs = Plan() with { Targets = new() { ["app changelog"] = sentry } };
        Assert.Contains(AuthoritySimulation.Build(run, inputs).Candidates.Adds,
            c => c.Edit.From == mobile && c.Edit.To == sentry && c.Anchor == "app changelog");
    }

    [Theory]
    [InlineData("dpa")]
    [InlineData("data-processing-agreement/")]
    [InlineData("legal/agreements")]
    [InlineData("trust")]
    [InlineData("trust-center/controls")]
    public void Trust_and_legal_pages_cannot_offer_or_receive_recommendations(string path)
    {
        var run = Site();
        var url = Root + path;
        run.Pages.Add(Page(url, "Feature flags"));
        run.Links.Add(Edge(Root, url));
        run.KeywordHits.Add(new() { Keyword = Topic, Url = url, BodyCount = 1 });
        Assert.DoesNotContain(AuthoritySimulation.Build(run, Plan()).Candidates.Adds, c => c.Edit.From == url);
        var inputs = Plan() with { Targets = new() { [Topic] = url } };
        Assert.DoesNotContain(AuthoritySimulation.Build(run, inputs).Candidates.Adds, c => c.Edit.To == url);
    }

    [Fact]
    public void Cumulative_choices_are_deterministic_and_weighted_changes_include_losses()
    {
        var run = Site();
        run.Pages[2].HasSearchPerformanceRow = true;
        run.Pages[2].Impressions = 300;
        var inputs = Plan() with { PriorityUrls = [Learn] };
        var result = AuthoritySimulation.Build(run, inputs);
        Assert.True(result.Candidates.Weights[Guide] > result.Candidates.Weights[Learn]);
        foreach (var action in new[] { "add", "remove" })
        {
            var edits = new List<(string, string, string)>();
            var prior = result.Graph.Before.Weighted(result.Candidates.Weights);
            foreach (var e in result.Effects.Where(e => e.Candidate.Edit.Action == action && e.Scenario != "Single"))
            {
                var edit = e.Candidate.Edit;
                edits.Add((edit.Action, edit.From, edit.To));
                var rows = WhatIfEngine.Apply(run, edits, []);
                var weighted = rows.Sum(r => result.Candidates.Weights.GetValueOrDefault(r.Url) * r.After);
                Assert.Equal(weighted, e.WeightedAfter!.Value, 13);
                Assert.Equal(weighted - prior, e.Marginal, 13);
                prior = weighted;
            }
            Assert.True(edits.Count > 1);
        }
        run.Pages.Reverse();
        run.Links.Reverse();
        run.KeywordHits.Reverse();
        Assert.Equal(result.Effects, AuthoritySimulation.Build(run, inputs).Effects);
    }

    [Fact]
    public void Five_hundred_pages_yield_shortlisted_portfolios_for_both_actions()
    {
        var run = Site();
        run.Pages.Add(Page(Root + "alt", "SDK integration"));
        run.KeywordHits.Add(new() { Url = Root + "alt", Keyword = "SDK integration", TitleHits = 1 });
        run.KeywordHits.Add(new() { Url = Sdk, Keyword = "SDK integration", BodyCount = 1 });
        for (var i = 0; i < 500; i++)
        {
            var url = Root + i;
            run.Pages.Add(Page(url));
            run.Links.Add(Edge(Root, url));
            run.KeywordHits.Add(new() { Keyword = Topic, Url = url, BodyCount = 1 });
        }
        var result = AuthoritySimulation.Build(run, Plan());
        Assert.Equal(200, result.Effects.Count);
        Assert.Contains(result.Candidates.Adds, c => c.Edit.To == Root + "alt");
        foreach (var action in new[] { "add", "remove" })
        {
            var portfolios = result.Effects.Where(e => e.Candidate.Edit.Action == action && e.Scenario == "Portfolio");
            Assert.Equal([10, 25, 50], portfolios.Select(e => e.Step));
        }
    }

    [Fact]
    public void Export_requires_explicit_review_and_round_trips_quoted_urls_across_continuation_sheets()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var run = Site();
            var file = Path.Combine(folder.FullName, "review.xlsx");
            ExcelReport.WriteCopies(run, [file], new() { Search = Plan() }, dataRowsPerSheet: 1);
            var saved = File.ReadAllBytes(file);
            Assert.Throws<InvalidDataException>(() => ReviewedLinks.Export(file, run));
            Assert.Equal(saved, File.ReadAllBytes(file));
            using (var package = new ExcelPackage(new FileInfo(file)))
            {
                var sheets = package.Workbook.Worksheets;
                Assert.Contains("Estimates", sheets["Authority Simulation"].Cells["A2"].Text);
                Assert.NotNull(sheets["Link Opportunities 2"]);
                foreach (var sheet in sheets.Where(s => s.Name.StartsWith("Link Opportunities")))
                    sheet.Cells["A5"].Value = sheet.Cells["C5"].Text == Learn && sheet.Cells["B5"].Text == "add"
                        ? "Accept" : "Reject";
                package.Save();
            }
            run.CrawledAt = run.CrawledAt.AddMinutes(1);
            Assert.Throws<InvalidDataException>(() => ReviewedLinks.Export(file, run));
            run.CrawledAt = DateTimeOffset.UnixEpoch;
            var export = ReviewedLinks.Export(file, run);
            Assert.Equal(("add", Learn, Guide), Assert.Single(WhatIfEngine.ReadCsv(export)));
            Assert.Throws<IOException>(() => ReviewedLinks.Export(file, run));
        }
        finally { folder.Delete(true); }
    }
}
