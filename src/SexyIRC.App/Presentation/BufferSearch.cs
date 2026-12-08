namespace SexyIRC.App.Presentation;

/// <summary>Ctrl+F search over the rows on screen: which lines match, where, and moving between them. Case-insensitive.</summary>
public static class BufferSearch
{
    /// <summary>Indexes of the line rows whose text column contains <paramref name="term"/> (none for a blank term).</summary>
    public static List<int> Matches(IReadOnlyList<BufferRow> rows, string term)
    {
        var found = new List<int>();
        if (string.IsNullOrWhiteSpace(term)) return found;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] is LineRow { Line: var l } && BufferRows.TextColumn(l).Contains(term, StringComparison.OrdinalIgnoreCase))
                found.Add(i);
        return found;
    }

    /// <summary>Every non-overlapping occurrence of <paramref name="term"/> in <paramref name="text"/>.</summary>
    public static List<(int Start, int Length)> Ranges(string text, string term)
    {
        var ranges = new List<(int, int)>();
        if (term.Length == 0) return ranges;
        for (int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
            ranges.Add((at, term.Length));
        return ranges;
    }

    /// <summary>
    /// Match after moving <paramref name="delta"/> from <paramref name="current"/> among <paramref name="count"/>,
    /// wrapping around; with nothing selected (-1) ↑ (-1) starts at the newest and ↓ at the oldest. -1 when none.
    /// </summary>
    public static int Step(int current, int count, int delta)
    {
        if (count == 0) return -1;
        if (current < 0) return delta < 0 ? count - 1 : 0;
        return ((current + delta) % count + count) % count;
    }
}
