namespace PageRank_Crawler.Evidence;

public sealed record PhaseTwoOptions(
    bool Assets,
    bool RuntimeText,
    bool NodeStacks,
    bool Desktop,
    bool OwnerInventory
);

internal sealed record PhaseTwoMapping(
    string SourceKey,
    string Metric,
    string Baseline,
    string PreviousEvidence,
    string Plan,
    string Fixture
);

internal static class PhaseTwoCatalog
{
    internal const string Version =
        "Google Content Warehouse 0.4.0 / EWC-126 revision 2 / phase 2 v1";
    internal static readonly IReadOnlyList<PhaseTwoMapping> Rows = Read();

    private static List<PhaseTwoMapping> Read()
    {
        using var s = typeof(PhaseTwoCatalog).Assembly.GetManifestResourceStream(
            "PhaseTwoMappings"
        )!;
        using var reader = new StreamReader(s);
        reader.ReadLine();
        var rows = new List<PhaseTwoMapping>();
        while (reader.ReadLine() is { } line)
        {
            var p = line.Split('\t');
            if (p.Length != 6)
                throw new InvalidDataException("Invalid phase 2 mapping");
            rows.Add(new(p[0], p[1], p[2], p[3], p[4], p[5]));
        }
        return rows;
    }
}
