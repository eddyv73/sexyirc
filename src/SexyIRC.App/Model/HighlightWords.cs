using System.Globalization;

namespace SexyIRC.App.Model;

/// <summary>The words the user wants flagged as mentions, besides their own nick.</summary>
public static class HighlightWords
{
    /// <summary>True when <paramref name="plainText"/> (no mIRC codes) holds any of <paramref name="words"/> as a whole word.</summary>
    public static bool Matches(IReadOnlyList<string> words, string plainText)
    {
        foreach (var w in words)
            if (Buffer.IsMention(plainText, w)) return true;
        return false;
    }

    /// <summary>The first word of <paramref name="input"/>, trimmed and lowercase (invariant); null when there is none.</summary>
    public static string? Normalize(string input)
    {
        var word = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return word?.ToLower(CultureInfo.InvariantCulture);
    }
}
