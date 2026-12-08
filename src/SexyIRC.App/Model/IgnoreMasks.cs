using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>Per-network ignore masks (<c>nick!user@host</c> with <c>*</c> and <c>?</c> wildcards). UI-free.</summary>
public static class IgnoreMasks
{
    /// <summary>"bob" → "bob!*@*"; "*@host" → "*!*@host"; anything with "!" is kept as typed.</summary>
    public static string Normalize(string nickOrMask)
    {
        var s = nickOrMask.Trim();
        if (s.Contains('!')) return s;
        return s.Contains('@') ? "*!" + s : s + "!*@*";
    }

    /// <summary>
    /// True when <paramref name="sourceMask"/> (a message prefix; missing user/host count as empty) matches any of
    /// <paramref name="masks"/>, folding case with <paramref name="mapping"/>. A null prefix never matches.
    /// </summary>
    public static bool Matches(IEnumerable<string> masks, string? sourceMask, CaseMapping mapping)
    {
        if (string.IsNullOrEmpty(sourceMask)) return false;
        string full = Full(sourceMask);
        string folded = IrcCaseMapping.ToLower(full, mapping);
        foreach (var mask in masks)
            if (Glob(IrcCaseMapping.ToLower(Normalize(mask), mapping), folded)) return true;
        return false;
    }

    private static string Full(string prefix)
    {
        int bang = prefix.IndexOf('!');
        int at = prefix.IndexOf('@', bang + 1);
        string nick = bang >= 0 ? prefix[..bang] : at >= 0 ? prefix[..at] : prefix;
        string user = bang >= 0 ? (at > bang ? prefix[(bang + 1)..at] : prefix[(bang + 1)..]) : "";
        string host = at >= 0 ? prefix[(at + 1)..] : "";
        return $"{nick}!{user}@{host}";
    }

    // Iterative wildcard match with backtracking to the last '*'.
    private static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t])) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
