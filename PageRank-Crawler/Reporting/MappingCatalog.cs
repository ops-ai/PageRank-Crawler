namespace PageRank_Crawler.Reporting;

internal sealed record MappingRow(string SourceKey, string Baseline, string PreviousEvidence, string SnapshotEvidence,
    string Measurement, string Fixture, string Subject, string Units, string Component);

internal static class MappingCatalog
{
    internal const string Version = "Google Content Warehouse 0.4.0 / EWC-126 revision 2 / local metrics v1";
    private static readonly Lazy<IReadOnlyList<MappingRow>> Catalog = new(Read);
    internal static IReadOnlyList<MappingRow> Rows => Catalog.Value;

    private static IReadOnlyList<MappingRow> Read()
    {
        using var stream = typeof(MappingCatalog).Assembly.GetManifestResourceStream("PhaseOneMappings")!;
        using var reader = new StreamReader(stream);
        reader.ReadLine();
        var rows = new List<MappingRow>();
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            if (fields.Length != 9) throw new InvalidDataException("Invalid phase 1 mapping row.");
            rows.Add(new(fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6], fields[7], fields[8]));
        }
        return rows;
    }
}
