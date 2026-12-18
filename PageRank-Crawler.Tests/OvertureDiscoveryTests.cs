using System.Net;
using System.Text.Json;
using DuckDB.NET.Data;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public sealed class OvertureDiscoveryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("maps-'test-").FullName;
    private static readonly StoreSite Site = new("1", "Brand", "https://example.org", "Private address",
        40, -83, true, "", "", null);
    private const string Version = "2026-12-16.10";
    private const string Key = $"release/{Version}/theme=divisions/type=division/part-0.parquet";

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void Skips_ineligible_missing_and_invalid_sites_before_cache_or_network_access()
    {
        var (areas, note) = OvertureDiscovery.Discover([Site with { Eligible = false },
            Site with { Latitude = double.NaN }, Site with { Longitude = null }], 5, "", true, default);
        Assert.Empty(areas);
        Assert.Contains("no eligible", note);
        Assert.Throws<OperationCanceledException>(() =>
            OvertureDiscovery.Discover([Site], 5, "", true, new CancellationToken(true)));
    }

    [Fact]
    public void Discovers_valid_nearby_points_across_markets_from_cached_parquet()
    {
        var path = Path.Combine(root, Version, "part-0.parquet");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = new DuckDBConnection("Data Source=:memory:");
        db.Open();
        using var cmd = db.CreateCommand();
        static string Point(double latitude)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write((byte)1);
            writer.Write(1);
            writer.Write(-83d);
            writer.Write(latitude);
            return Convert.ToHexString(bytes.ToArray());
        }

        // All rows overlap the coarse box. The final distance check must use the WKB point.
        cmd.CommandText = $$"""
            COPY (
                WITH points AS (
                    SELECT '00000000-0000-0000-0000-' || lpad(n::varchar, 12, '0') AS id,
                           subtype, label, city, lat, n
                    FROM (VALUES
                        (1,'neighborhood','North','Columbus',40.0),
                        (1,'neighborhood','North','Columbus',40.0),
                        (2,'microhood','West','Dublin',40.01),
                        (3,'neighborhood',' NORTH ','Columbus',40.02),
                        (4,'neighborhood','North','Dublin',40.02),
                        (5,'locality','City','Columbus',40.0),
                        (6,'neighborhood','Too far','Columbus',40.10),
                        (7,'neighborhood','No locality',NULL,40.0),
                        (8,'microhood','Ambiguous','Dublin',40.0),
                        (9,'neighborhood','Invalid','Dublin',40.0)
                    ) AS t(n, subtype, label, city, lat)
                ), paths AS (
                    SELECT *, [{'division_id':'parent','subtype':'locality','name':'Township'},
                                {'division_id':'child','subtype':'locality','name':city},
                                {'division_id':id,'subtype':subtype,'name':label}] AS hierarchy FROM points
                )
                SELECT id, subtype, {'primary':label} AS names, 'US' AS country, 'US-OH' AS region,
                       {'xmin':-83,'xmax':-83,'ymin':40,'ymax':40.1} AS bbox,
                       unhex(CASE WHEN n=9 THEN '01'
                                  WHEN lat=40.01 THEN '{{Point(40.01)}}'
                                  WHEN lat=40.02 THEN '{{Point(40.02)}}'
                                  WHEN lat=40.10 THEN '{{Point(40.10)}}'
                                  ELSE '{{Point(40)}}' END) AS geometry,
                       CASE WHEN n=8 THEN [hierarchy,hierarchy] ELSE [hierarchy] END AS hierarchies
                FROM paths
            ) TO '{{path.Replace("'", "''")}}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
        var release = new OvertureCache.Release(Version, [new("part-0.parquet", new FileInfo(path).Length)]);
        File.WriteAllText(Path.Combine(root, "latest.json"), JsonSerializer.Serialize(release));

        var (areas, note) = OvertureDiscovery.Discover([Site, Site with { Eligible = false, Latitude = 40.1 }],
            5, root, false, default);
        Assert.Contains("cached", note);
        Assert.Contains("Skipped 2", note);
        Assert.Contains("3 nearby neighborhoods", note);
        Assert.Equal(4, areas.Count);
        var aliases = areas.Where(a => a.City == "Columbus").Select(a => a.Id).ToArray();
        Assert.Equal(["overture:00000000-0000-0000-0000-000000000001",
            "overture:00000000-0000-0000-0000-000000000003"], aliases);
        var merged = NeighborhoodInputs.Load(null, discovered: areas).Areas;
        Assert.Equal(3, merged.Count);
        var first = Assert.Single(merged, a => a.City == "Columbus");
        Assert.Equal("North", first.Name);
        Assert.True(first.CoordinateConflict);
        Assert.Contains("000000000003", first.Source);
        var inventory = Path.Combine(root, "inventory.json");
        File.WriteAllText(inventory, JsonSerializer.Serialize(new { version = 1, selected = new[] { aliases[1] } }));
        Assert.True(Assert.Single(NeighborhoodInputs.Load(inventory, discovered: areas).Areas,
            a => a.City == "Columbus").Selected);
        File.WriteAllText(inventory, JsonSerializer.Serialize(new { version = 1, excluded = new[] { aliases[1] } }));
        Assert.DoesNotContain(NeighborhoodInputs.Load(inventory, discovered: areas).Areas, a => a.City == "Columbus");
        var west = Assert.Single(areas, a => a.Name == "West");
        Assert.True(west.Imported);
        Assert.False(west.CoordinateConflict);
        Assert.Equal("overture:00000000-0000-0000-0000-000000000002", west.Id);
        Assert.Equal(("Dublin", "OH", "US"), (west.City, west.Region, west.Country));
        Assert.Equal((40.01, -83d), (west.Latitude, west.Longitude));
        Assert.Contains(Version, west.Source);
        Assert.Contains("microhood", west.Source);
        Assert.Equal(new DateOnly(2026, 12, 16), west.AsOf);
        Assert.Single(OvertureDiscovery.Discover([Site], .5, root, false, default).Areas);
    }

    private sealed class Bucket(string key = Key, long size = 12) : HttpMessageHandler
    {
        internal int Calls;
        internal bool Offline;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Offline) throw new HttpRequestException();
            Assert.Equal("overturemaps-us-west-2.s3.us-west-2.amazonaws.com", request.RequestUri!.Host);
            var content = request.RequestUri.PathAndQuery switch
            {
                "/?list-type=2&prefix=release/&delimiter=/" =>
                    $"<CommonPrefixes><Prefix>release/{Version}/</Prefix></CommonPrefixes>" +
                    "<CommonPrefixes><Prefix>release/2026-12-16.9/</Prefix></CommonPrefixes>",
                $"/?list-type=2&prefix=release/{Version}/theme=divisions/type=division/" =>
                    $"<Contents><Key>{key}</Key><Size>{size}</Size></Contents>",
                "/" + Key => null,
                _ => throw new InvalidOperationException("Unexpected request")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content == null ? new ByteArrayContent("PAR1testPAR1"u8.ToArray())
                    : new StringContent($"<ListBucketResult xmlns='urn:s3'><IsTruncated>false</IsTruncated>{content}</ListBucketResult>")
            });
        }
    }

    [Fact]
    public async Task Publishes_complete_download_then_uses_cache_and_reports_stale_fallback()
    {
        var bucket = new Bucket();
        using var client = new HttpClient(bucket);
        var (release, _) = await OvertureCache.Get(root, false, default, client);
        Assert.Equal(Version, release.Version);
        Assert.Equal("PAR1testPAR1", File.ReadAllText(release.PathFor(root, release.Parts.Single())));
        Assert.Equal(3, bucket.Calls);
        await OvertureCache.Get(root, false, default, client);
        Assert.Equal(3, bucket.Calls);
        await OvertureCache.Get(root, true, default, client);
        Assert.Equal(5, bucket.Calls);
        File.WriteAllText(release.PathFor(root, release.Parts.Single()), "bad-content!");
        await OvertureCache.Get(root, false, default, client);
        Assert.Equal(8, bucket.Calls);
        File.SetLastWriteTimeUtc(Path.Combine(root, "latest.json"), DateTime.UtcNow.AddDays(-8));
        bucket.Offline = true;
        Assert.Contains("refresh failed", (await OvertureCache.Get(root, false, default, client)).Status);
        Assert.Equal(9, bucket.Calls);
    }

    [Theory]
    [InlineData(Key, 13)]
    [InlineData(Key, 3000000000L)]
    [InlineData(Key + "/../part-bad.parquet", 12)]
    public async Task Rejects_wrong_size_and_unsafe_paths_without_publishing(string key, long size)
    {
        using var client = new HttpClient(new Bucket(key, size));
        await Assert.ThrowsAsync<InvalidDataException>(() => OvertureCache.Get(root, false, default, client));
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }
}
