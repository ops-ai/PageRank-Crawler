using System.Buffers.Binary;
using System.Text.RegularExpressions;
using DuckDB.NET.Data;

namespace PageRank_Crawler.Reporting;

internal static class OvertureDiscovery
{
    internal static (IReadOnlyList<NeighborhoodArea> Areas, string Note) Discover(IReadOnlyList<StoreSite> sites,
        double radiusMiles, string cacheRoot, bool refresh, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(radiusMiles) || radiusMiles <= 0) throw new ArgumentOutOfRangeException(nameof(radiusMiles));
        var stores = sites.Where(s => s.Eligible && s.Latitude is >= -90 and <= 90 && s.Longitude is >= -180 and <= 180)
            .DistinctBy(s => (s.Latitude, s.Longitude)).ToArray();
        if (stores.Length == 0) return ([], "Overture discovery skipped because no eligible sites have coordinates.");

        var root = Path.GetFullPath(cacheRoot);
        var (release, status) = OvertureCache.Get(root, refresh, cancellationToken).GetAwaiter().GetResult();
        using var db = new DuckDBConnection("Data Source=:memory:");
        db.Open();
        using var command = db.CreateCommand();
        // Read WKB directly. Neither a spatial extension nor any remote file system is needed.
        command.CommandText = """
            SET autoinstall_known_extensions=false;
            SET autoload_known_extensions=false;
            SET enable_geoparquet_conversion=false;
            SET threads=4;
            SET memory_limit='512MiB';
            SET temp_directory='';
            """;
        command.ExecuteNonQuery();

        // A conservative bounding box prunes Parquet row groups. Distances use the exact point below.
        var delta = radiusMiles / 69;
        var edge = stores.Max(s => Math.Abs(s.Latitude!.Value)) + delta;
        var width = edge >= 90 ? 360 : delta / Math.Cos(edge * Math.PI / 180);
        var west = stores.Min(s => s.Longitude!.Value) - width;
        var east = stores.Max(s => s.Longitude!.Value) + width;
        if (west < -180 || east > 180) (west, east) = (-180, 180);

        command.CommandText = """
            SELECT geometry, id, subtype, names.primary, country, region,
                   CASE WHEN len(hierarchies) = 1 AND hierarchies[1][-1].division_id = id
                        THEN list_filter(hierarchies[1], lambda h: h.subtype = 'locality')[-1].name END AS city
            FROM read_parquet($file, hive_partitioning=false)
            WHERE subtype IN ('neighborhood','microhood')
              AND bbox.ymax >= $south AND bbox.ymin <= $north AND bbox.xmax >= $west AND bbox.xmin <= $east
            """;
        command.Parameters.Add(new DuckDBParameter("south", stores.Min(s => s.Latitude!.Value) - delta));
        command.Parameters.Add(new DuckDBParameter("north", stores.Max(s => s.Latitude!.Value) + delta));
        command.Parameters.Add(new DuckDBParameter("west", west));
        command.Parameters.Add(new DuckDBParameter("east", east));
        var file = new DuckDBParameter("file", "");
        command.Parameters.Add(file);
        var date = release.Date;
        var nearby = new List<NeighborhoodArea>();
        int unresolved = 0;
        using var registration = cancellationToken.Register(command.Cancel);
        try
        {
            foreach (var part in release.Parts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                file.Value = release.PathFor(root, part);
                using var rows = command.ExecuteReader();
                while (rows.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (rows.IsDBNull(0) || !TryPoint((byte[])rows.GetValue(0), out var lat, out var lon)) continue;
                    var point = new NeighborhoodArea("", "", "", "", "", lat, lon, "", date);
                    if (!stores.Any(s => Math.Abs(s.Latitude!.Value - lat) <= delta
                        && NeighborhoodPlanner.Miles(point, s) <= radiusMiles)) continue;

                    string Field(int i) => rows.IsDBNull(i) ? "" : rows.GetString(i).Trim();
                    var country = Field(4);
                    var region = Field(5);
                    var name = Field(3);
                    var city = Field(6);
                    if (!Guid.TryParseExact(Field(1), "D", out var id) || id == Guid.Empty
                        || !Regex.IsMatch(country, "^[A-Z]{2}$") || !region.StartsWith(country + "-", StringComparison.Ordinal)
                        || !Regex.IsMatch(region[3..], "^[A-Z0-9]{1,3}$")
                        || name.Length is 0 or > 512 || city.Length is 0 or > 512 || name.Any(char.IsControl) || city.Any(char.IsControl))
                    {
                        unresolved++;
                        continue;
                    }
                    nearby.Add(point with
                    {
                        Id = $"overture:{id}", Name = name, Country = country, Region = region[3..], City = city,
                        Source = $"Overture Maps {release.Version} division/{Field(2)} {id}", Imported = true
                    });
                }
            }
        }
        catch (DuckDBException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();

        var unique = nearby.Distinct().OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        if (unique.DistinctBy(a => a.Id).Count() != unique.Count)
            throw new InvalidDataException("Conflicting Overture division IDs.");
        var areas = unique.GroupBy(a => (a.Country, a.Region, City: NeighborhoodInputs.Normalize(a.City),
            Name: NeighborhoodInputs.Normalize(a.Name))).Select(group =>
        {
            var first = group.First();
            return first with
            {
                Source = group.Count() == 1 ? first.Source : string.Join(" | ", group.Select(a =>
                    FormattableString.Invariant($"{a.Source} ({a.Latitude}, {a.Longitude})"))),
                CoordinateConflict = group.Any(a => a.Latitude != first.Latitude || a.Longitude != first.Longitude)
            };
        }).ToArray();
        return (areas, $"Overture Maps Foundation divisions {release.Version} ({status}). {areas.Length} nearby neighborhoods " +
            $"and microhoods. Skipped {unresolved} nearby records with missing or ambiguous identity or locality. " +
            "© OpenStreetMap contributors (ODbL), geoBoundaries, Esri Community Maps contributors and LINZ (CC BY 4.0). " +
            "https://docs.overturemaps.org/attribution/#divisions");
    }

    // Overture division points use 2D WKB, in longitude/latitude order. Never substitute a rounded bbox.
    private static bool TryPoint(ReadOnlySpan<byte> wkb, out double lat, out double lon)
    {
        lat = lon = 0;
        if (wkb.Length != 21 || wkb[0] > 1) return false;
        if (wkb[0] == 1)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(wkb[1..]) != 1) return false;
            lon = BinaryPrimitives.ReadDoubleLittleEndian(wkb[5..]);
            lat = BinaryPrimitives.ReadDoubleLittleEndian(wkb[13..]);
        }
        else
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(wkb[1..]) != 1) return false;
            lon = BinaryPrimitives.ReadDoubleBigEndian(wkb[5..]);
            lat = BinaryPrimitives.ReadDoubleBigEndian(wkb[13..]);
        }
        return lat is >= -90 and <= 90 && lon is >= -180 and <= 180;
    }
}
