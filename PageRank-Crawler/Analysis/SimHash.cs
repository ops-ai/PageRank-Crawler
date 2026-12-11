using System.Numerics;

namespace PageRank_Crawler.Analysis;

public static class SimHash
{
    public static ulong Compute(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
            return 0;

        var features = tokens.Count < 3 ? tokens : Trigrams(tokens);
        var vector = new int[64];
        foreach (var feature in features)
        {
            var hash = Mix(feature);
            for (var bit = 0; bit < 64; bit++)
                vector[bit] += ((hash >> bit) & 1) == 1 ? 1 : -1;
        }

        ulong fingerprint = 0;
        for (var bit = 0; bit < 64; bit++)
        {
            if (vector[bit] > 0)
                fingerprint |= 1UL << bit;
        }

        return fingerprint;
    }

    public static int Distance(ulong left, ulong right) => BitOperations.PopCount(left ^ right);

    private static IEnumerable<string> Trigrams(IReadOnlyList<string> tokens)
    {
        for (var i = 0; i < tokens.Count - 2; i++)
            yield return tokens[i] + " " + tokens[i + 1] + " " + tokens[i + 2];
    }

    private static ulong Mix(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var character in value)
        {
            hash ^= character;
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
