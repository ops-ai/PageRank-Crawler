using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public class TopicAnalysisTests
{
    private static SnapshotPage Page(string path) => new()
    {
        Url = Site + path, StatusCode = 200, Indexable = true, IndexableReason = "indexable"
    };

    private static SnapshotLink Edge(string from, string to, double weight = 1, string region = "main") =>
        new() { From = Site + from, To = Site + to, Region = region, Weight = weight };

    private static RunSnapshot Planted()
    {
        var run = Run();
        foreach (var topic in new[] { "flags", "rollouts" })
        {
            var paths = new[] { $"/{topic}", $"/{topic}/a", $"/{topic}/b" };
            foreach (var path in paths)
            {
                var page = Page(path);
                page.Title = $"{topic} guide | Example";
                run.Pages.Add(page);
                foreach (var other in paths.Where(other => other != path)) run.Links.Add(Edge(path, other));
            }
        }
        run.KeywordHits = [
            new() { Url = Site + "/flags/b", Keyword = "feature flags", H1Hits = 1 },
            new() { Url = Site + "/flags", Keyword = "feature flags", BodyCount = 2 }
        ];
        run.Pages.Add(Page("/alone"));
        run.Links.Add(Edge("/flags", "/rollouts", .1));
        foreach (var page in run.Pages.Take(6))
            run.Links.Add(new() { From = page.Url, To = Site + "/alone", Region = "nav", Weight = .4, Count = 900 });
        return run;
    }

    [Fact]
    public void Editorial_excludes_menus_preserves_isolates_and_measures_weak_bridges()
    {
        var run = Planted();
        var analysis = TopicAnalysis.Build(run);
        var editorial = analysis.Clusters.Where(c => c.Projection == "Editorial").ToList();
        Assert.Equal(3, editorial.Count);
        var flags = Assert.Single(editorial, c => c.Label == "feature flags");
        Assert.Equal(3, flags.Members.Count);
        Assert.Equal(Site + "/flags/b", flags.Representative);
        Assert.Equal(1, flags.Outbound);
        Assert.Equal(0, flags.Inbound);
        Assert.Equal(6, flags.Internal);
        Assert.Equal(12 / 12.1, flags.Cohesion!.Value, 10);
        Assert.Equal(1d, flags.Members.Sum(m => m.Share!.Value), 10);
        var rollouts = Assert.Single(editorial, c => c.Label == "rollouts");
        Assert.Equal(1, rollouts.Inbound);
        Assert.Equal(0, rollouts.Outbound);
        var orphan = Assert.Single(editorial, c => c.Isolate);
        Assert.Null(orphan.Cohesion);
        Assert.Null(Assert.Single(orphan.Members).Share);
        Assert.Equal(Site + "/alone", orphan.Representative);
        Assert.DoesNotContain(analysis.Clusters, c => c.Projection == "Structural" && c.Isolate);
        var before = System.Text.Json.JsonSerializer.Serialize(analysis);
        run.Pages.Reverse();
        run.Links.Reverse();
        run.KeywordHits.Reverse();
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(TopicAnalysis.Build(run)));
    }

    [Fact]
    public void Eligible_directed_pairs_use_max_weight_within_each_projection()
    {
        var run = Run();
        run.Pages = [Page("/A"), Page("/a"), Page("/error"), Page("/pdf"), Page("/nofollow"), Page("/search"),
            Page("/redirect"), Page("/blocked"), Page("/excluded")];
        run.Pages[2].Error = "Failed to fetch";
        run.Pages[3].Http = new() { MediaType = "application/pdf" };
        run.Pages[5].GscOnly = true;
        run.Pages[6].StatusCode = 301;
        run.Pages[6].IndexableTarget = Site + "/a";
        run.Pages[7].RobotsAllowed = false;
        run.Pages[8].Indexable = false;
        run.Pages[8].IndexableReason = "noindex";
        run.Links = [Edge("/A", "/a", .2), Edge("/A", "/a", .3), Edge("/A", "/a", .4, "nav"),
            Edge("/A", "/A"), Edge("/A", "/missing"), Edge("/a", "/A", double.NaN), Edge("/a", "/A", -1)];
        run.Links[1].Count = 200;
        var nofollow = Edge("/A", "/nofollow");
        nofollow.Nofollow = true;
        run.Links.Add(nofollow);
        var external = Edge("/nofollow", "/A");
        external.External = true;
        run.Links.Add(external);
        foreach (var page in run.Pages.Skip(2).Where(p => !p.Url.EndsWith("/nofollow", StringComparison.Ordinal)))
        {
            run.Links.Add(new() { From = page.Url, To = Site + "/A", Region = "main" });
            run.Links.Add(new() { From = Site + "/A", To = page.Url, Region = "main" });
        }
        foreach (var editorial in new[] { true, false })
        {
            var graph = TopicGraph.Build(run, editorial);
            Assert.Equal(3, graph.Pages.Length);
            Assert.False(graph.Preview);
            var pair = Assert.Single(graph.Links);
            Assert.Equal(Site + "/A", pair.From);
            Assert.Equal(Site + "/a", pair.To);
            Assert.Equal(editorial ? .3 : .4, pair.Weight);
        }
    }

    [Fact]
    public void Empty_graph_and_single_page_have_no_invented_authority()
    {
        var run = Run();
        Assert.Empty(TopicAnalysis.Build(run).Clusters);
        run.Pages.Add(Page("/one"));
        var results = TopicAnalysis.Build(run);
        Assert.Equal(2, results.Clusters.Count);
        Assert.All(results.Clusters, c =>
        {
            Assert.True(c.Isolate);
            Assert.Null(Assert.Single(c.Members).Share);
        });
    }

    [Theory]
    [InlineData(.8, 2)]
    [InlineData(.1, 4)]
    public void A_second_louvain_level_joins_strongly_connected_pairs_only(double bridge, int expected)
    {
        var run = Run();
        run.Pages = Enumerable.Range(0, 8).Select(i => Page("/" + i)).ToList();
        for (var i = 0; i < 8; i += 2)
            run.Links.Add(Edge("/" + i, "/" + (i + 1)));
        run.Links.Add(Edge("/1", "/2", bridge));
        run.Links.Add(Edge("/5", "/6", bridge));
        var groups = TopicAnalysis.Build(run).Clusters.Where(c => c.Projection == "Editorial").ToArray();
        Assert.Equal(expected, groups.Length);
        Assert.All(groups, c =>
        {
            Assert.Equal(8 / expected, c.Members.Count);
            Assert.Equal(1, c.Members.Sum(m => m.Share!.Value), 10);
        });
    }

    [Fact]
    public void Directed_authority_conserves_dangling_mass_and_flags_weakly_linked_topic_pages()
    {
        var run = Run();
        run.Pages = Enumerable.Range(0, 4).Select(i => Page("/" + i)).ToList();
        foreach (var page in run.Pages) page.Title = "Example";
        run.KeywordHits = [
            new() { Url = Site + "/0", Keyword = "guide", TitleHits = 1 },
            new() { Url = Site + "/1", Keyword = "guide", H1Hits = 1 },
            new() { Url = Site + "/2", Keyword = "guide", AnchorHits = 500 }
        ];
        for (var i = 0; i < 4; i++)
            for (var j = i + 1; j < 4; j++) run.Links.Add(Edge("/" + i, "/" + j, double.MaxValue));
        var group = Assert.Single(TopicAnalysis.Build(run).Clusters, c => c.Projection == "Editorial");
        Assert.Contains("Possible pillar gap", group.Review);
        Assert.Equal(1d, group.Cohesion);
        Assert.Equal(1d, group.Members.Sum(m => m.Share!.Value), 10);
        Assert.Equal(1d, group.Members.Single(m => m.Url == Site + "/2").Restart);
        Assert.Equal(3d, group.Members.Single(m => m.Url == Site + "/0").Restart);
        Assert.Equal(Site + "/3", group.Representative);
    }

    [Fact]
    public void A_high_share_body_only_representative_prompts_review_even_if_another_page_targets_the_topic()
    {
        var run = Run();
        run.Pages = [Page("/a"), Page("/b"), Page("/hub")];
        run.Links = [Edge("/a", "/hub"), Edge("/b", "/hub"), Edge("/hub", "/a"), Edge("/hub", "/b")];
        run.KeywordHits = [
            new() { Url = Site + "/a", Keyword = "guide", UrlHits = 1 },
            new() { Url = Site + "/b", Keyword = "guide", TitleHits = 1 },
            new() { Url = Site + "/hub", Keyword = "guide", BodyCount = 100, HeadingHits = 1 }
        ];
        var group = Assert.Single(TopicAnalysis.Build(run).Clusters, c => c.Projection == "Editorial");
        Assert.Equal(Site + "/hub", group.Representative);
        Assert.False(group.Members[0].Targeted);
        Assert.All(group.Members.Skip(1), m => Assert.True(m.Targeted));
        Assert.Contains("Topic mismatch", group.Review);
        Assert.DoesNotContain("Possible pillar gap", group.Review);
    }

    [Fact]
    public void Missing_regions_and_page_directives_never_create_editorial_links()
    {
        var run = Run();
        run.Pages = [Page("/one"), Page("/two"), Page("/three")];
        run.Pages[0].XRobotsTag = "nofollow";
        run.Links = [Edge("/one", "/two"), Edge("/two", "/three", region: "")];
        var groups = TopicAnalysis.Build(run).Clusters;
        Assert.Equal(3, groups.Count(c => c.Isolate && c.Projection == "Editorial"));
        Assert.Single(groups, c => c.Isolate && c.Projection == "Structural");
    }

    [Fact]
    public void Preview_replay_keeps_raw_indexability_and_links_to_split_topic_sheets()
    {
        var run = Planted();
        foreach (var page in run.Pages)
        {
            page.Indexable = false;
            page.IndexableReason = "noindex";
        }
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            ExcelReport.WriteCopies(run, [path], dataRowsPerSheet: 2);
            using var book = new ExcelPackage(new FileInfo(path));
            var sheets = book.Workbook.Worksheets;
            var clusters = sheets["Topic Clusters"];
            var pages = sheets["Topic Authority"];
            Assert.Contains("Preview", clusters.Cells["A2"].Text);
            Assert.Contains("noindex", sheets["Topic Authority 2"].Cells["A2"].Text);
            Assert.Contains("Louvain", clusters.Cells["A3"].Text);
            Assert.Contains("Google", pages.Cells["A3"].Text);
            Assert.Contains(sheets["Crawl Summary"].Cells,
                c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'Topic Clusters'!A1" });
            Assert.Contains(clusters.Cells, c => c.Hyperlink is ExcelHyperLink { ReferenceAddress: "'Topic Clusters 2'!A1" });
            Assert.Contains(clusters.Cells, c => c.Formula.Contains("#'Topic Authority'!", StringComparison.Ordinal));
            Assert.Contains(pages.Cells, c => c.Formula.Contains("#'Topic Clusters'!", StringComparison.Ordinal));
            Assert.Equal(14, sheets.Where(s => s.Name.StartsWith("Topic Authority", StringComparison.Ordinal))
                .Sum(s => s.Tables[0].Address.Rows - 1));
            var spill = sheets["Topic Authority 2"];
            Assert.Equal(pages.Cells["A5"].Text, spill.Cells["A5"].Text);
            Assert.Contains("#'Topic Clusters'!", spill.Cells["D5"].Formula);
            Assert.Contains("#'Topic Authority 2'!", clusters.Cells["D6"].Formula);
            Assert.Equal("No", spill.Cells["M5"].Text);
            Assert.Equal("noindex", spill.Cells["N5"].Text);
            Assert.All(run.Pages, p => Assert.False(p.Indexable));
        }
        finally { folder.Delete(true); }
    }
}
