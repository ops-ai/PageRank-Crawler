using System.Text;

namespace PageRank_Crawler.Analysis;

public static class TextTokens
{
    public static List<string> Tokenize(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return tokens;

        var current = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(char.ToLowerInvariant(character));
                continue;
            }

            if (current.Length == 0)
                continue;

            tokens.Add(current.ToString());
            current.Clear();
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }
}
