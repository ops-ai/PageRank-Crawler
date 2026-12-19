using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class GraphRouteTests
{
    private static SnapshotPage Page(string path) =>
        new() { Url = Site + path, StatusCode = 200, Indexable = true, Depth = 1 };

    private static SnapshotLink Link(string from, string to, string region = "main") =>
        new() { From = Site + from, To = Site + to, Region = region };

    [Fact]
    public void Followed_links_distinguish_seeded_pages_from_navigation_and_preserve_redirects()
    {
        var run = Run();
        run.StartUrl += "start";
        run.Pages = [Page("/"), Page("/finder"), Page("/A"), Page("/a"), Page("/guide"), Page("/split"), Page("/pair"),
            new() { Url = run.StartUrl, StatusCode = 302, FinalUrl = Site + "/" },
            new() { Url = Site + "/old", StatusCode = 301, FinalUrl = Site + "/A",
                Redirects = [new() { From = Site + "/old", StatusCode = 301, To = Site + "/mid" },
                    new() { From = Site + "/mid", StatusCode = 308, To = Site + "/A" }] }];
        run.Pages[4].Depth = 0;
        run.Pages[4].InSitemap = true;
        run.Pages[1].Indexable = false;
        run.Pages[1].IndexableReason = "noindex";
        run.Links = [Link("/", "/finder", "nav"), Link("/", "/finder", "footer"),
            Link("/finder", "/old"), Link("/guide", "/"), Link("/split", "/pair"), Link("/pair", "/split"),
            Link("/finder", "/a")];
        run.Links[^1].Nofollow = true;
        run.Links[0].Count = 500;
        var graph = new RouteGraph(run, false);
        var main = new RouteGraph(run, true);
        var cuts = new RouteCuts(graph);
        int Id(string path) => graph.Destinations[Site + path];
        Assert.Equal(1, graph.In[Id("/finder")]);
        Assert.Equal(2, graph.Home.Distance[Id("/A")]);
        Assert.Equal(Id("/A"), Id("/old"));
        Assert.Contains("/start [302, final only]", graph.Path(Id("/A")));
        Assert.Contains("/old [301] → https://example.test/mid [308] → https://example.test/A", graph.Path(Id("/A")));
        Assert.Equal(-1, graph.Home.Distance[Id("/a")]);
        Assert.Equal(-1, main.Home.Distance[Id("/A")]);
        Assert.Equal(-1, graph.Home.Distance[Id("/guide")]);
        Assert.Equal(0, graph.In[Id("/guide")]);
        Assert.Single(graph.Out[Id("/guide")]);
        Assert.Equal(cuts.Component[graph.Root], cuts.Component[Id("/guide")]);
        Assert.NotEqual(cuts.Component[graph.Root], cuts.Component[Id("/split")]);
        Assert.Equal(cuts.Component[Id("/split")], cuts.Component[Id("/pair")]);
        Assert.NotEqual(new RouteCuts(main).Component[main.Root], new RouteCuts(main).Component[Id("/finder")]);
    }

    [Fact]
    public void Directed_removal_finds_fragile_routes_and_verifies_backups_on_a_diamond()
    {
        var run = Run();
        run.Pages = [Page("/"), Page("/a"), Page("/b"), Page("/hub"), Page("/target"), Page("/trap")];
        run.Links = [Link("/", "/a"), Link("/", "/b"), Link("/a", "/hub"), Link("/b", "/hub"),
            Link("/hub", "/target"), Link("/target", "/hub"), Link("/trap", "/")];
        var g = new RouteGraph(run, false);
        int Id(string path) => g.Destinations[Site + path];
        var a = Id("/a");
        var hub = Id("/hub");
        var target = Id("/target");
        var audit = new RouteAudit(g, new() { [target] = "Priority URL" });
        Assert.Equal(6, audit.Samples);
        Assert.Equal(1, audit.Rank[hub]);
        Assert.Equal(audit.Rank[g.Root], audit.Rank[hub]);
        Assert.Equal(4d, audit.Scores[hub]);
        Assert.Equal(2d, audit.Scores[a]);
        Assert.Contains(hub, audit.Cuts.Articulations);
        Assert.DoesNotContain(a, audit.Cuts.Articulations);
        Assert.Equal(2, audit.Cuts.Bridges.Count);
        var cut = Assert.Single(audit.Impacts, r => r.Link?.From == hub && r.Node == target);
        Assert.Equal("Bridge", cut.Kind);
        Assert.Equal(1, cut.Lost);
        Assert.Equal(1, cut.LostTargets);
        Assert.Equal("No observed path", cut.After);
        Assert.Contains("Priority URL", cut.TargetExamples);
        Assert.Equal(0, Assert.Single(audit.Impacts, r => r.Link?.From == target).Lost);
        Assert.Equal(0, Assert.Single(audit.Impacts, r => r.Link?.From == Id("/trap")).Lost);
        var articulation = Assert.Single(audit.Impacts, r => r.Node == hub && r.Link == null);
        Assert.Equal(1, articulation.Lost);
        Assert.Equal(1, articulation.LostTargets);
        var backup = Assert.Single(audit.Impacts, r => r.Node == a && r.Link == null);
        Assert.Equal(0, backup.Lost);
        Assert.Contains("/a →", backup.Before);
        Assert.Contains("/b →", backup.After);
        Assert.EndsWith("/target", backup.After);
    }

    [Fact]
    public void Backward_links_can_hide_a_directed_cut_even_when_no_weak_bridge_exists()
    {
        var run = Run();
        run.Pages = [Page("/"), Page("/one"), Page("/two")];
        run.Links = [Link("/", "/one"), Link("/one", "/two"), Link("/two", "/")];
        var audit = new RouteAudit(new RouteGraph(run, false), []);
        Assert.Empty(audit.Cuts.Bridges);
        Assert.Empty(audit.Cuts.Articulations);
        Assert.Equal(2, Assert.Single(audit.Impacts, r => r.Link?.From == 0).Lost);
        Assert.Equal(1, Assert.Single(audit.Impacts, r => r.Link == null && r.Node == 1).Lost);
    }

    [Fact]
    public void Invalid_landings_missing_coverage_and_nofollow_cannot_create_access()
    {
        var run = Run();
        run.Pages = [Page("/"), Page("/blocked"), Page("/gsc"), Page("/broken"), Page("/pdf"),
            Page("/none"), Page("/untouched"),
            new() { Url = Site + "/out", StatusCode = 302, FinalUrl = Site + "/untouched",
                Redirects = [new() { From = Site + "/out", To = "https://external.test/", StatusCode = 302 }] }];
        run.Pages[1].RobotsAllowed = false;
        run.Pages[2].GscOnly = true;
        run.Pages[3].Error = "fetch failed";
        run.Pages[4].Http = new() { MediaType = "application/pdf" };
        run.Pages[5].XRobotsTag = "nofollow";
        run.Links = run.Pages.Skip(1).Where(p => !p.Url.EndsWith("/untouched", StringComparison.Ordinal))
            .Select(p => new SnapshotLink { From = run.StartUrl, To = p.Url }).ToList();
        run.Links.Add(Link("/none", "/untouched"));
        var graph = new RouteGraph(run, false);
        Assert.Equal(5, graph.Missing);
        Assert.Equal(2, graph.Home.Order.Count);
        Assert.Equal(-1, graph.Home.Distance[graph.Destinations[Site + "/untouched"]]);
        run.StartUrl = Site + "/missing";
        var missing = new RouteGraph(run, false);
        Assert.Equal(-1, missing.Root);
        Assert.All(new RouteAudit(missing, []).Impacts, r => Assert.Null(r.Lost));
    }

    [Fact]
    public void Mapped_comparison_retains_case_redirects_and_compares_url_peers_across_origins()
    {
        var old = Run();
        old.Pages = [Page("/"), Page("/A"), Page("/a"), Page("/old")];
        old.Links = [Link("/", "/A")];
        const string stage = "https://stage.test";
        var run = new RunSnapshot { StartUrl = stage + "/" };
        run.Pages = [.. new[] { "/", "/One", "/one", "/old" }.Select(p =>
            new SnapshotPage { Url = stage + p, Indexable = true, StatusCode = 200 })];
        run.Links = [new() { From = run.StartUrl, To = stage + "/one", Region = "main" }];
        run.Pages.Add(new() { Url = stage + "/alias", StatusCode = 301, FinalUrl = stage + "/One" });
        var redirects = new Dictionary<string, string>
        {
            [Site + "/"] = stage + "/",
            [Site + "/A"] = stage + "/alias",
            [Site + "/a"] = Site + "/one"
        };
        var changes = RouteComparison.Compare(new(old, false), new(run, false), redirects).ToList();
        var loss = Assert.Single(changes, r => r.Result == "Route lost");
        Assert.Equal(Site + "/A", loss.Source);
        Assert.Equal(stage + "/alias", loss.Destination);
        Assert.Contains("Shift", loss.Community);
        Assert.Equal(stage + "/one", Assert.Single(changes, r => r.Result == "Route gained").Destination);
        Assert.Equal(Site + "/old", Assert.Single(changes, r => r.Result == "Unknown").Source);
        Assert.Contains("−1, +1", changes.Single(c => c.Source == Site + "/").Community);
        redirects[Site + "/old"] = stage + "/One";
        Assert.StartsWith("Unknown", RouteComparison.Compare(new(old, false), new(run, false), redirects)
            .Single(c => c.Source == Site + "/A").Community);
    }

    [Fact]
    public void Sampling_and_bounded_removals_are_deterministic_on_long_paths()
    {
        var run = Run();
        run.Pages = Enumerable.Range(0, 1500).Select(i => Page("/" + i)).ToList();
        run.StartUrl = run.Pages[0].Url;
        run.Links = Enumerable.Range(0, 1499).Select(i => Link("/" + i, "/" + (i + 1))).ToList();
        var graph = new RouteGraph(run, false);
        var audit = new RouteAudit(graph, []);
        Assert.Equal(128, audit.Samples);
        Assert.Equal(1498, audit.Cuts.Articulations.Count);
        Assert.Equal(1499, audit.Cuts.Bridges.Count);
        Assert.Equal(512, audit.Impacts.Count);
        Assert.True(audit.Candidates > audit.Impacts.Count);
        Assert.Contains("trace previous", graph.Path(graph.Destinations[Site + "/1499"]));
        run.Pages.Reverse();
        run.Links.Reverse();
        var replay = new RouteAudit(new RouteGraph(run, false), []);
        Assert.Equal(audit.Scores, replay.Scores);
        Assert.Equal(audit.Impacts, replay.Impacts);
    }

    [Fact]
    public void Workbook_shows_unknowns_targets_coverage_and_split_sheet_navigation()
    {
        var run = Run();
        run.Limits = new(4, 3, 2, 10, false, false);
        run.Patterns.Add(new() { Discovered = 8, Crawled = 4 });
        run.Pages = [Page("/"), Page("/hub"), Page("/target"), Page("/guide")];
        run.Pages[3].InSitemap = true;
        run.Pages[3].Depth = 0;
        foreach (var p in run.Pages)
        {
            p.Indexable = false;
            p.IndexableReason = "noindex";
        }
        run.Links = [Link("/", "/hub"), Link("/hub", "/target"), Link("/guide", "/")];
        var inputs = new NeighborhoodInputs { Search = new()
        {
            Baseline = run, PriorityUrls = [Site + "/target", Site + "/missing"],
            Targets = new() { ["feature delivery"] = Site + "/target" }
        }};
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "routes.xlsx");
            ExcelReport.WriteCopies(run, [file], inputs, dataRowsPerSheet: 3);
            using var package = new ExcelPackage(new FileInfo(file));
            var tabs = package.Workbook.Worksheets;
            var sheet = tabs["Content Islands"];
            Assert.Contains("Preview", sheet.Cells["A2"].Text);
            Assert.Contains("Caps of 4 pages", sheet.Cells["A2"].Text);
            Assert.Contains("omissions recorded — 4", sheet.Cells["A2"].Text);
            Assert.Contains("manual", sheet.Cells["A3"].Text);
            Assert.Contains("Sitemap-only candidates — 1", sheet.Cells["A3"].Text);
            Assert.Equal("Sitemap-only candidate", sheet.Cells["C6"].Text);
            Assert.Equal("1", sheet.Cells["I6"].Text);
            Assert.Contains("Priority URL", tabs["Content Islands 2"].Cells["D5"].Text);
            Assert.Contains("feature delivery", tabs["Content Islands 2"].Cells["D5"].Text);
            Assert.Equal("Unknown — excluded", tabs["Content Islands 2"].Cells["C6"].Text);
            Assert.Contains("removals tested", tabs["Critical Paths"].Cells["A3"].Text);
            Assert.Equal("Same depth", tabs["Graph Changes"].Cells["B5"].Text);
            foreach (var name in new[] { "Content Islands", "Critical Paths", "Graph Changes" })
            {
                Assert.Contains(tabs["Crawl Summary"].Cells, c =>
                    c.Hyperlink is ExcelHyperLink link && link.ReferenceAddress == $"'{name}'!A1");
                Assert.Equal($"'{name} 2'!A1", Assert.IsType<ExcelHyperLink>(tabs[name].Cells["F1"].Hyperlink).ReferenceAddress);
                Assert.All(tabs.Where(s => s.Name.StartsWith(name, StringComparison.Ordinal)), s =>
                    Assert.Equal("'Crawl Summary'!A1", Assert.IsType<ExcelHyperLink>(s.Cells["D1"].Hyperlink).ReferenceAddress));
            }
            Assert.All(run.Pages, p => Assert.False(p.Indexable));
        }
        finally { folder.Delete(true); }
    }
}
