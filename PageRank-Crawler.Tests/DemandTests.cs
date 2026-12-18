using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Configuration;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;
using static PageRank_Crawler.Tests.ReportFixtures;

namespace PageRank_Crawler.Tests;

public sealed class DemandTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private const string Preferred = Site + "/Store";
    private const string Alternate = Site + "/store";
    private static readonly DateOnly Capture = new(2026, 1, 2);
    private static readonly DemandExport Default = new("Research", "US", "en", Capture, "terms.csv");

    public void Dispose() => directory.Delete(true);

    private string Write(string name, string content)
    {
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    private SearchInputs Load(RunSnapshot run, params DemandExport[] exports)
    {
        var plan = Write("search.json", JsonSerializer.Serialize(new
        {
            targets = new Dictionary<string, string> { ["gym"] = Preferred, ["gym near me"] = Preferred },
            demandExports = exports
        }));
        return SearchInputs.Load(ReportOptions.Parse(new(), ["--search-plan", plan]), run);
    }

    private static RunSnapshot Pages(string second = "Fitness club")
    {
        var run = Run();
        run.Pages = [
            new() { Url = Preferred, Title = "Fitness club", StatusCode = 200, Indexable = true },
            new() { Url = Alternate, Title = second, StatusCode = 200, Indexable = true }
        ];
        run.KeywordHits = [
            new() { Url = Preferred, Keyword = "gym", TitleHits = 1 },
            new() { Url = Alternate, Keyword = "gym", H1Hits = 1 }
        ];
        return run;
    }

    [Fact]
    public void Replay_separates_three_kinds_of_similarity_from_link_groups_and_keeps_source_rows()
    {
        Write("terms.csv", """
            Keyword,Monthly searches US,Volume source,Market,Retrieved,Cluster,Intent,Preferred path,Editorial action
            gym,12,Bulk,English / United States,2026-01-02,Fitness,Buy,/old,"Verify price, then route"
            other,0,Bulk,English / United States,2026-01-02,Fitness,Learn,/,Review
            """);
        Write("ranks.csv", """
            Query,Domain,US position,Ranking URL as exported,Date
            gym,peer.test,2,http://peer.test/Upper/,2026-01-02
            """);
        Write("gsc.csv", """
            Query,Page,Impressions,Clicks,Position,Start,End
            gym,,30,2,3.5,2025-12-01,2025-12-31
            gym,https://example.test/Store,18,0,7,2025-12-01,2025-12-31
            gym,https://example.test/store,22,2,4,2025-12-01,2025-12-31
            other,,1,0,,2025-12-01,2025-12-31
            """);
        var run = Pages();
        var inputs = Load(run, Default with { Rankings = "ranks.csv", Gsc = "gsc.csv" });
        var path = Path.Combine(directory.FullName, "report.xlsx");
        ExcelReport.WriteCopies(run, [path], new() { Search = inputs, Mode = LocationMode.Off });
        using var workbook = new ExcelPackage(new FileInfo(path));
        var sheets = workbook.Workbook.Worksheets;
        var groups = sheets["Demand Communities"];
        Assert.NotEqual(groups.Cells["B2"].Text, groups.Cells["B3"].Text);
        foreach (var column in new[] { "D", "E", "F" })
        {
            Assert.NotEmpty(groups.Cells[column + "2"].Text);
            Assert.Equal(groups.Cells[column + "2"].Text, groups.Cells[column + "3"].Text);
        }
        Assert.NotNull(sheets["Topic Authority"].Cells["H1"].Hyperlink);
        var gaps = sheets["Pillar Page Gaps"];
        Assert.Equal(Preferred, gaps.Cells["B2"].Text);
        Assert.Equal(0, gaps.Cells["F3"].GetValue<int>());
        Assert.Contains(gaps.Cells, cell => cell.Text == "Verify price, then route");
        var competition = sheets["Keyword Competition"];
        Assert.Contains("Unintended", competition.Cells["C2"].Text);
        Assert.Equal(Alternate, competition.Cells["D2"].Text);
        Assert.Equal("Possible duplicate", competition.Cells["E2"].Text);
        Assert.Equal("30", competition.Cells["M2"].Text);
        Assert.Equal("", competition.Cells["D3"].Text);
        Assert.Equal("0", competition.Cells["N3"].Text);
        Assert.Equal(3, sheets["Demand Landing Pages"].Dimension.End.Row);
        var rivals = sheets["Competitor Gaps"];
        Assert.Equal("http://peer.test/Upper/", rivals.Cells["C2"].Text);
        Assert.Equal("No ranking row", rivals.Cells["I3"].Text);
        Assert.Contains(rivals.Cells, cell => cell.Text == "ranks.csv:2");
        Assert.Equal("unknown", sheets["Demand Scope"].Cells["D2"].Text);
    }

    [Fact]
    public void Counts_only_within_alias_groups_and_preserves_unknown_zero_conflicting_and_distinct_variants()
    {
        Write("terms.csv", """
            Keyword,Monthly searches,Alias of
            fitness center,14,
            gym,14,fitness center
            GYM,14,fitness center
            gyms,14,
            zero,0,
            missing,,
            other,10,
            other spelling,20,other
            C#,2,
            C++,3,
            """);
        var run = Pages();
        var inputs = Load(run, Default);
        var analysis = new DemandAnalysis(inputs.Demand.Single(), null, new(run, inputs), inputs);
        var rows = analysis.Terms.ToDictionary(t => t.Term.Query);
        Assert.Equal(10, rows.Count);
        Assert.Equal(14, rows["fitness center"].CountedVolume);
        Assert.Null(rows["GYM"].CountedVolume);
        Assert.Null(rows["gym"].CountedVolume);
        Assert.Equal(Preferred, rows["fitness center"].Preferred);
        Assert.Equal(14, rows["gyms"].CountedVolume);
        Assert.Equal(0, rows["zero"].CountedVolume);
        Assert.Null(rows["missing"].CountedVolume);
        Assert.Null(rows["other"].CountedVolume);
        Assert.Null(rows["other spelling"].CountedVolume);
        Assert.Equal(2, rows["C#"].CountedVolume);
        Assert.Equal(3, rows["C++"].CountedVolume);
        Assert.All(rows.Values, r => Assert.Empty(r.Rankings));
    }

    [Fact]
    public void Rank_movement_requires_same_scope_query_and_exact_url_and_explicit_loss()
    {
        Write("terms.csv", "Keyword,Monthly searches\ngym,5\nabsent,");
        Write("prior.csv", """
            Query,Domain,Position,Ranking URL
            gym,peer.test,6,https://peer.test/Gym
            absent,peer.test,4,https://peer.test/
            """);
        Write("current.csv", """
            Query,Domain,Position,Ranking URL,Status
            gym,peer.test,2,https://peer.test/Gym,ranked
            gym,peer.test,1,https://peer.test/gym,ranked
            gym,example.test,,https://example.test/Store,lost
            """);
        var prior = Default with { Rankings = "prior.csv" };
        var current = Default with { Rankings = "current.csv", Captured = Capture.AddDays(1) };
        var run = Pages();
        var inputs = Load(run, current, prior, current with { Market = "CA" }, current with { Device = "mobile" },
            current with { Language = "fr" }, current with { Source = "Other" });
        var path = Path.Combine(directory.FullName, "history.xlsx");
        ExcelReport.WriteCopies(run, [path], new() { Search = inputs, Mode = LocationMode.Off });
        using var workbook = new ExcelPackage(new FileInfo(path));
        var sheet = workbook.Workbook.Worksheets["Competitor Gaps"];
        var rows = Enumerable.Range(2, sheet.Dimension.End.Row - 1).ToArray();
        var moved = Assert.Single(rows, row => sheet.Cells[row, 12].Text != "");
        Assert.Equal("-4", sheet.Cells[moved, 12].Text);
        Assert.Equal("https://peer.test/Gym", sheet.Cells[moved, 7].Text);
        Assert.Equal(5, rows.Count(row => sheet.Cells[row, 9].Text == "Reported lost"));
        Assert.Equal(5, rows.Count(row => sheet.Cells[row, 9].Text == "No ranking row"));
    }

    [Theory]
    [InlineData("springfield wash", "Fitness club", "Shared local intent")]
    [InlineData("gym near me", "Fitness club", "Shared local intent")]
    [InlineData("gym", "Fitness club tutorial", "Possible complementary tutorial")]
    [InlineData("gym", "Membership prices", "Potential competing destinations")]
    public void Overlapping_pairs_distinguish_local_tutorial_and_competing_intent(string query, string title, string finding)
    {
        var metadata = query == "springfield wash" ? "Local,Visit" : ",";
        Write("terms.csv", $"Keyword,Monthly searches,Cluster,Intent\n{query},5,{metadata}");
        var run = Pages(title);
        run.GscImported = true;
        run.Gsc = new() { StartDate = "2025-12-01", EndDate = "2025-12-31" };
        run.Queries = [new() { Query = query, Page = Preferred, Impressions = 4 },
            new() { Query = query, Page = Alternate, Impressions = 4 }];
        var inputs = Load(run, Default with { Market = "ALL", Language = "all", Device = "all", UseSnapshotGsc = true });
        var term = Assert.Single(new DemandAnalysis(inputs.Demand.Single(), null, new(run, inputs), inputs).Terms);
        Assert.Equal(2, term.Leaders.Length);
        Assert.Null(term.Property);
        Assert.Equal(finding, Assert.Single(term.Comparisons).Finding);
        Assert.Null(Load(run, Default).Demand.Single().Search);
        Assert.Throws<InvalidDataException>(() => Load(run, Default with { UseSnapshotGsc = true }));
    }

    [Theory]
    [InlineData("Keyword,Monthly searches US,Market\ngym,1,CA")]
    [InlineData("Keyword,Monthly searches,Device\ngym,1,mobile")]
    [InlineData("Keyword,Monthly searches,Retrieved\ngym,1,2026-01-03")]
    [InlineData("Keyword,Monthly searches CA\ngym,1")]
    [InlineData("Keyword,Monthly searches\ngym,-1")]
    [InlineData("Keyword,Monthly searches,Alias of\ngym,2,missing")]
    [InlineData("Keyword,Monthly searches,Alias of\ngym,2,gym near me\ngym near me,2,gym")]
    public void Rejects_invalid_terms_before_rendering(string csv)
    {
        Write("terms.csv", csv);
        Assert.Throws<InvalidDataException>(() => Load(Run(), Default));
    }

    [Theory]
    [InlineData("gym,peer.test,2,https://bad.test/Gym")]
    [InlineData("gym,peer.test,2,https://person@peer.test/Gym")]
    [InlineData("gym,peer.test,2,https://peer.test/Gym?token=sensitive")]
    [InlineData("gym,peer.test,,https://peer.test/Gym")]
    [InlineData("gym,peer.test,0,https://peer.test/Gym")]
    public void Rejects_invalid_rank_rows_without_echoing_secrets(string row)
    {
        Write("terms.csv", "Keyword,Monthly searches\ngym,1");
        Write("rank.csv", $"Query,Domain,Position,Ranking URL\n{row}");
        var error = Assert.Throws<InvalidDataException>(() => Load(Run(), Default with { Rankings = "rank.csv" }));
        Assert.DoesNotContain("sensitive", error.Message);
    }

    [Theory]
    [InlineData("/platform/sdk", "/blog/platform-sdk", "Possible complementary tutorial")]
    [InlineData("/guides/sdk", "/blog/benchmarks-sdk", "Complementary benchmark")]
    [InlineData("/platform", "/tutorials/sdk", "Possible complementary tutorial")]
    public void Generic_shared_headings_do_not_override_distinct_page_roles(string first, string second, string expected)
    {
        Write("terms.csv", "Keyword,Monthly searches\nsdk,4");
        var run = Pages();
        run.Pages[0].Url = Site + first;
        run.Pages[1].Url = Site + second;
        foreach (var page in run.Pages)
        {
            page.Title = "Example SDK for search tools";
            run.KeywordHits.Add(new() { Url = page.Url, Keyword = "sdk", TitleHits = 1 });
        }
        var inputs = Load(run, Default) with { Targets = new() { ["sdk"] = Site + first } };
        var assessment = Assert.Single(new DemandAnalysis(inputs.Demand.Single(), null, new(run, inputs), inputs).Terms);
        Assert.Equal(expected, Assert.Single(assessment.Comparisons).Finding);
    }

    [Fact]
    public void Brand_only_matches_remain_target_evidence_without_joining_unrelated_groups()
    {
        Write("terms.csv", "Keyword,Monthly searches\nfitness club,4");
        var run = Pages();
        foreach (var hit in run.KeywordHits) hit.Keyword = "Fitness Club";
        var inputs = Load(run, Default) with { Brands = ["fitness club"] };
        var graph = new DemandCommunities(run, inputs);
        Assert.Empty(graph.Keywords.Membership);
        Assert.Empty(graph.Content.Membership);
        Assert.Equal(2, graph.Matches["FITNESS CLUB"].Count());
    }

    [Fact]
    public void Zero_impressions_stay_in_raw_evidence_without_creating_leaders_or_competition()
    {
        Write("terms.csv", "Keyword,Monthly searches\ngym,15\ngym near me,3");
        Write("search.csv", """
            Query,Page,Impressions,Clicks,Position,Start,End
            gym,https://example.test/store,0,0,,2025-12-01,2025-12-31
            gym near me,https://example.test/Store,2,0,6,2025-12-01,2025-12-31
            gym near me,https://example.test/store,0,0,,2025-12-01,2025-12-31
            """);
        var run = Pages();
        run.KeywordHits.Clear();
        var inputs = Load(run, Default with { Gsc = "search.csv" });
        var analysis = new DemandAnalysis(inputs.Demand.Single(), null, new(run, inputs), inputs);
        Assert.Empty(analysis.Queries.Membership);
        Assert.Empty(analysis.Queries.Features[Alternate]);
        var zero = Assert.Single(analysis.Terms, t => t.Term.Query == "gym");
        Assert.Empty(zero.Leaders);
        Assert.Equal(0, Assert.Single(zero.Pairs).Impressions);
        Assert.Equal("No positive GSC page impressions", zero.Alignment);
        var mixed = Assert.Single(analysis.Terms, t => t.Term.Query == "gym near me");
        Assert.Equal(Preferred, Assert.Single(mixed.Leaders));
        Assert.All(analysis.Terms, t => Assert.Equal("No second candidate", Assert.Single(t.Comparisons).Evidence));
        var path = Path.Combine(directory.FullName, "zeros.xlsx");
        ExcelReport.WriteCopies(run, [path], new() { Search = inputs, Mode = LocationMode.Off });
        using var book = new ExcelPackage(new FileInfo(path));
        var raw = book.Workbook.Worksheets["Demand Landing Pages"];
        Assert.Equal("0", raw.Cells["E2"].Text);
        Assert.False(raw.Cells["H2"].GetValue<bool>());
        Assert.True(raw.Cells["H3"].GetValue<bool>());
        Assert.False(raw.Cells["H4"].GetValue<bool>());
    }

    [Fact]
    public void Owned_leader_mismatch_is_visible_without_GSC_even_when_a_peer_ranks_lower()
    {
        Write("terms.csv", "Keyword,Monthly searches\ngym,15");
        Write("ranks.csv", """
            Query,Domain,Position,Ranking URL
            gym,example.test,2,https://example.test/store
            gym,peer.test,6,https://peer.test/Gym
            gym,example.test,8,https://example.test/Store
            """);
        var run = Pages();
        var inputs = Load(run, Default with { Rankings = "ranks.csv" });
        var path = Path.Combine(directory.FullName, "owned.xlsx");
        ExcelReport.WriteCopies(run, [path], new() { Search = inputs, Mode = LocationMode.Off });
        using var book = new ExcelPackage(new FileInfo(path));
        var competition = book.Workbook.Worksheets["Keyword Competition"];
        Assert.Equal("No paired GSC observation", competition.Cells["C2"].Text);
        Assert.Equal("Unintended owned ranking", competition.Cells["AC2"].Text);
        Assert.Equal(Alternate, competition.Cells["AD2"].Text);
        var gaps = book.Workbook.Worksheets["Competitor Gaps"];
        Assert.Equal("Unintended owned ranking", gaps.Cells["V2"].Text);
        Assert.Equal(Alternate, gaps.Cells["W2"].Text);
        Assert.Contains("preferred destination", gaps.Cells["E2"].Text);
    }

    [Fact]
    public void Owned_rank_alignment_honors_baseline_redirects_exact_queries_ties_and_unknowns()
    {
        const string production = "https://live.test";
        var run = Pages();
        var plan = new SearchInputs
        {
            Baseline = new() { StartUrl = production + "/" },
            Redirects = new() { [production + "/old"] = Preferred }
        };
        var graph = new DemandCommunities(run, plan);
        var scope = new DemandScope("Research", "US", "en", "unknown", "live.test");
        Ranking Row(string url, int? position = 1) => new("gym", "live.test", url, position, "ranks.csv:2");
        OwnedRanking Compare(params Ranking[] ranks) => OwnedRanking.Compare(ranks, scope, Preferred, graph);
        Assert.Equal("Preferred leads", Compare(Row(production + "/Store")).Alignment);
        Assert.Equal("Preferred leads", Compare(Row(production + "/old")).Alignment);
        Assert.Equal("Preferred among tied leaders", Compare(Row(production + "/Store"), Row(production + "/Wrong")).Alignment);
        Assert.Equal("Unintended owned ranking", Compare(Row(production + "/Store?other")).Alignment);
        Assert.StartsWith("Unknown", Compare(Row("https://blog.live.test/Store")).Alignment);
        Assert.StartsWith("Unknown", Compare(Row(production + "/Store", null)).Alignment);
        Assert.StartsWith("Unknown", Compare().Alignment);
        Assert.StartsWith("Unknown", OwnedRanking.Compare([Row(production + "/Store")], scope, "", graph).Alignment);
    }
}
