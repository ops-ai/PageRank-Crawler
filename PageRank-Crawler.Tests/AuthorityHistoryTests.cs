using System.Security.Cryptography;
using System.Text.Json;
using PageRank_Crawler.Commands;

namespace PageRank_Crawler.Tests;

public sealed class AuthorityHistoryTests : IDisposable
{
    private const string SITE = "https://example.test";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("authority-history-");
    private string PathOf(string name) => Path.Combine(directory.FullName, name);
    private string Manifest => PathOf("manifest.json");
    private string Output => PathOf("history.json");
    private string[] Args => [Manifest, Output];
    private void Run() => AuthorityHistoryCommand.Run(Args, default);
    public void Dispose() => directory.Delete(true);

    private void Save(string name, object data) => File.WriteAllBytes(PathOf(name), JsonSerializer.SerializeToUtf8Bytes(data));

    private void Crawl(string name = "crawl", string site = SITE, string date = "2025-01-01T00:00:00Z",
        bool preview = false, string? graphEnvironment = null) => Save(name, new
    {
        startUrl = site + "/",
        crawledAt = date,
        graphEnvironment,
        pages = new List<string> { "A", "a", "b" }.Select(path => new
        {
            url = site + "/" + path, statusCode = 200, title = path, indexable = true,
            xRobotsTag = preview ? "noindex" : ""
        }),
        links = new[]
        {
            new { from = site + "/A", to = site + "/a", region = "nav" },
            new { from = site + "/a", to = site + "/b", region = "nav" }
        }
    });

    private static object Row(string path, int count = 3, string start = "2025-02-01", string? end = null,
        string market = "US", string device = "mobile", string query = "coffee", string cohort = "shops",
        string site = SITE) => new
    {
        url = site + "/" + path, start, end = end ?? start, market, device, query, cohort, impressions = count
    };

    private static object Pair(string id, string snapshot = "crawl", string environment = "default") =>
        new { id, snapshot, observations = id, environment };

    private void Plan(params object[] pairs) => Save("manifest.json", new { version = 1, pairs });
    private JsonElement History() => JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Output));
    private static string? Get(JsonElement row, string key) => row.GetProperty(key).GetString();

    [Fact]
    public async Task Replays_unchanged_prefix_then_adds_distinct_crawls_in_time_order()
    {
        Crawl("newer", date: "2025-02-10T01:00:00+01:00");
        Save("march", new[] { Row("A", 3, "2025-03-01"), Row("a", 2, "2025-03-01"), Row("b", 1, "2025-03-01") });
        var march = Pair("march", "newer");
        Plan(march);
        Assert.Equal(0, await Program.DispatchAsync(["authority-history", .. Args], default));
        File.SetLastWriteTimeUtc(Output, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var modified = File.GetLastWriteTimeUtc(Output);
        var bytes = File.ReadAllBytes(Output);
        Run();
        Assert.Equal(modified, File.GetLastWriteTimeUtc(Output));
        Assert.Equal(bytes, File.ReadAllBytes(Output));

        Crawl();
        Save("feb", new[] { Row("A", 1), Row("a", 2), Row("b", 3), Row("outside") });
        Plan(march, Pair("feb"));
        Run();
        var history = History();
        Assert.Equal(1, history.GetProperty("version").GetInt32());
        Assert.Equal("Authority v1", Get(history, "modelVersion"));
        var feb = history.GetProperty("pairs")[1];
        string Hash(string name) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathOf(name))));
        Assert.Equal(Hash("crawl"), Get(feb, "snapshotSha256"));
        Assert.Equal(Hash("feb"), Get(feb, "observationsSha256"));
        Assert.Equal("2025-01-01", Get(feb, "cutoff"));
        var trends = history.GetProperty("trends");
        Assert.Equal(28, trends.GetArrayLength());
        JsonElement Points(string model, string metric = "GSC impressions") => trends.EnumerateArray()
            .Single(t => Get(t, "model") == model && Get(t, "metric") == metric).GetProperty("points");
        var points = Points("Equal");
        Assert.Equal(2, points.GetArrayLength());
        Assert.Equal("feb", Get(points[0], "pairId"));
        Assert.Equal(4, points[0].GetProperty("submitted").GetInt32());
        Assert.Equal(3, points[0].GetProperty("sample").GetInt32());
        Assert.Equal(1d, points[0].GetProperty("spearman").GetDouble());
        Assert.Equal(-1d, points[1].GetProperty("spearman").GetDouble());
        Assert.Equal(Get(points[0], "sampleUrlsSha256"), Get(points[1], "sampleUrlsSha256"));
        Assert.Equal(2, Points("Main")[0].GetProperty("modelTies").GetInt32());
        Assert.Equal("Constant model", Get(Points("Main")[0], "status"));
        Assert.Equal(JsonValueKind.Null, Points("Placement", "Indexed")[0].GetProperty("spearman").ValueKind);
        Assert.Equal(3, Points("Discounted", "Indexed")[0].GetProperty("missing").GetInt32());
        var other = PathOf("second.json");
        AuthorityHistoryCommand.Run([Manifest, other], default);
        Assert.Equal(File.ReadAllBytes(Output), File.ReadAllBytes(other));
    }

    [Fact]
    public void Separates_exact_scopes_and_durations_and_records_exclusions()
    {
        Crawl();
        Crawl("other", SITE + ":8443");
        Crawl("preview", preview: true);
        Save("mixed", new[]
        {
            Row("a"), Row("A", cohort: "other"), Row("b", market: "UK"), Row("a", device: "all"),
            Row("a", query: "Coffee"), Row("a", end: "2025-02-07")
        });
        Save("port", new[] { Row("a", site: SITE + ":8443") });
        Save("other-env", new[] { Row("a") });
        Plan(Pair("mixed"), Pair("port", "other"), Pair("other-env", environment: "test"),
            new { id = "excluded", snapshot = "preview", observations = "mixed", environment = "preview" });
        Run();
        var history = History();
        Assert.Equal("Preview excluded", Get(history.GetProperty("pairs")[3], "status"));
        var trends = history.GetProperty("trends");
        Assert.Equal(8 * 28, trends.GetArrayLength());
        Assert.All(trends.EnumerateArray(), row =>
        {
            var point = Assert.Single(row.GetProperty("points").EnumerateArray());
            Assert.Equal(1, point.GetProperty("submitted").GetInt32());
            Assert.NotEqual("excluded", Get(point, "pairId"));
        });
    }

    [Fact]
    public void Rejects_changed_input_removed_pairs_corruption_and_concurrent_writers()
    {
        Crawl();
        Save("one", new[] { Row("A") });
        Save("two", new[] { Row("a", start: "2025-03-01") });
        Plan(Pair("one"), Pair("two"));
        Run();
        var original = File.ReadAllBytes(Output);
        Plan(Pair("one"));
        Assert.Throws<InvalidDataException>(Run);
        Plan(Pair("two"), Pair("one"));
        Assert.Throws<InvalidDataException>(Run);
        Plan(Pair("one"), Pair("two"));
        using (File.Open(Output + ".lock", FileMode.Open, FileAccess.Write, FileShare.None))
            Assert.Throws<IOException>(Run);
        File.AppendAllText(PathOf("one"), " ");
        Assert.Throws<InvalidDataException>(Run);
        Save("one", new[] { Row("A") });
        File.AppendAllText(PathOf("crawl"), " ");
        Assert.Throws<InvalidDataException>(Run);
        Crawl();
        Assert.Equal(original, File.ReadAllBytes(Output));
        var edited = File.ReadAllText(Output).Replace("Insufficient", "Edited");
        File.WriteAllText(Output, edited);
        Assert.Throws<InvalidDataException>(Run);
        Assert.Equal(edited, File.ReadAllText(Output));
        File.WriteAllText(Output, "{");
        Assert.ThrowsAny<JsonException>(Run);
        Assert.Equal("{", File.ReadAllText(Output));
    }

    [Fact]
    public void Fails_whole_batch_on_duplicates_leakage_future_or_missing_inputs()
    {
        Crawl();
        Save("first", new[] { Row("A") });
        Plan(Pair("first"));
        Run();
        var original = File.ReadAllBytes(Output);
        Plan(Pair("first"), Pair("first"));
        Assert.Throws<InvalidDataException>(Run);
        Plan(Pair("first"), Pair("bad"));
        Assert.Throws<FileNotFoundException>(Run);
        foreach (var item in new[]
        {
            Row("a"), Row("A", cohort: "duplicate"), Row("A", start: "2025-01-01"),
            Row("A", start: "9999-01-01"), Row("A", site: "https://other.test")
        })
        {
            Save("bad", new[] { item });
            Assert.Throws<InvalidDataException>(Run);
        }
        Save("bad", Array.Empty<object>());
        Assert.Throws<InvalidDataException>(Run);
        Assert.Throws<OperationCanceledException>(() => AuthorityHistoryCommand.Run(Args, new CancellationToken(true)));
        Assert.Equal(original, File.ReadAllBytes(Output));
        Assert.Empty(directory.GetFiles("*.tmp"));
    }

    [Fact]
    public void Requires_strict_manifest_and_unambiguous_dates_and_preserves_unrelated_output()
    {
        File.WriteAllText(Manifest, """{"version":1,"pairs":[],"version":2}""");
        Assert.Throws<JsonException>(Run);
        File.WriteAllText(Manifest, """{"version":1,"pairs":[{"id":"feb","snapshot":"crawl","observations":"feb"}]}""");
        Save("feb", new[] { Row("a") });
        Crawl(date: "2025-01-01T00:00:00");
        Assert.Throws<JsonException>(Run);
        Assert.False(File.Exists(Output));
        Crawl();
        File.WriteAllText(PathOf("crawl"), File.ReadAllText(PathOf("crawl"))
            .Replace("\"graphEnvironment\":null", "\"graphEnvironment\":\"prod\",\"graphEnvironment\":null"));
        Assert.ThrowsAny<JsonException>(Run);
        Save("crawl", new { startUrl = SITE, crawledAt = "2025-01-01T00:00:00Z", pages = Array.Empty<object>() });
        Assert.Throws<InvalidDataException>(Run);
        Assert.False(File.Exists(Output));
        Crawl();
        File.WriteAllText(Output, "{}");
        Assert.Throws<InvalidDataException>(Run);
        Assert.Equal("{}", File.ReadAllText(Output));
        Assert.Throws<ArgumentException>(() => AuthorityHistoryCommand.Run([Manifest, "x.xlsx"], default));
    }

    [Fact]
    public void Honors_saved_environments_and_rejects_mismatched_labels()
    {
        Crawl(graphEnvironment: "production");
        Crawl("stage", graphEnvironment: "Stage");
        Save("rows", new[] { Row("a") });
        Plan(new { id = "prod", snapshot = "crawl", observations = "rows" },
            new { id = "stage", snapshot = "stage", observations = "rows" });
        Run();
        var history = History();
        Assert.Equal("production", Get(history.GetProperty("pairs")[0], "environment"));
        Assert.Equal("Stage", Get(history.GetProperty("pairs")[1], "environment"));
        Assert.Equal(56, history.GetProperty("trends").GetArrayLength());
        Plan(Pair("rows", "stage", "stage"));
        Assert.Throws<InvalidDataException>(() =>
            AuthorityHistoryCommand.Run([Manifest, PathOf("fresh.json")], default));
        Assert.False(File.Exists(PathOf("fresh.json")));
    }

    [Fact]
    public void Keeps_exact_baseline_and_edit_periods_instead_of_combining_changes()
    {
        Crawl();
        object Change(string path, string editDate) => new
        {
            url = SITE + path, start = "2025-02-01", end = "2025-02-01", market = "US",
            device = "mobile", query = "tea", cohort = "cafes", editDate, editNote = "Updated links",
            baselineStart = "2024-12-30", baselineEnd = "2024-12-30", baselinePosition = 4, position = 3
        };
        Save("changes", new[] { Change("/A", "2025-01-03"), Change("/a", "2025-01-02") });
        Plan(Pair("changes"));
        Run();
        var series = History().GetProperty("trends").EnumerateArray()
            .Where(t => Get(t, "metric") == "Position improvement").ToArray();
        Assert.Equal(4, series.Length);
        Assert.All(series, item =>
        {
            var points = item.GetProperty("points");
            Assert.Equal(2, points.GetArrayLength());
            Assert.Equal("2024-12-30", Get(points[0], "baselineStart"));
            Assert.Equal("2025-01-02", Get(points[0], "editDate"));
            Assert.Equal("2025-01-03", Get(points[1], "editDate"));
            Assert.NotEqual(Get(points[0], "sampleUrlsSha256"), Get(points[1], "sampleUrlsSha256"));
            Assert.All(points.EnumerateArray(), point => Assert.Equal(1, point.GetProperty("sample").GetInt32()));
        });
    }
}
