using SexyIRC.App.Model;

namespace SexyIRC.App.Presentation;

/// <summary>A point of a buffer selection: a line and a character index in its <see cref="BufferRows.TextColumn"/>.</summary>
public readonly record struct SelectionPoint(BufferLine Line, int Char);

/// <summary>
/// The text selected in a buffer view, from <c>anchor</c> (where the drag started) to <c>focus</c>. Within one line it is
/// the characters between both points and copies just that fragment; across lines (or with <c>wholeLines</c>) every line
/// touched is selected whole and copies as "HH:MM &lt;nick&gt; texto" lines (<see cref="LineText.ForCopy"/>), skipping the
/// separator rows. Lines are told apart by reference: two equal lines are two lines.
/// </summary>
public sealed class BufferSelection
{
    private readonly Dictionary<BufferLine, int> _index = new(ReferenceEqualityComparer.Instance);
    private readonly int _start = -1;
    private readonly int _end = -1;
    private readonly int _startChar;
    private readonly int _endChar;

    public BufferSelection(IReadOnlyList<BufferRow> rows, SelectionPoint anchor, SelectionPoint focus, bool wholeLines = false)
    {
        Rows = rows;
        Anchor = anchor;
        Focus = focus;
        WholeLines = wholeLines;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] is LineRow r) _index[r.Line] = i;

        if (!_index.TryGetValue(anchor.Line, out int a) || !_index.TryGetValue(focus.Line, out int f))
        {
            IsEmpty = true;
            return;
        }
        bool sameLine = ReferenceEquals(anchor.Line, focus.Line);
        IsEmpty = sameLine && anchor.Char == focus.Char && !wholeLines;
        bool forward = a < f || (a == f && anchor.Char <= focus.Char);
        (_start, _startChar, _end, _endChar) = forward ? (a, anchor.Char, f, focus.Char) : (f, focus.Char, a, anchor.Char);
    }

    /// <summary>The rows the selection was made on (a view rebuilds it when its rows change).</summary>
    public IReadOnlyList<BufferRow> Rows { get; }

    public SelectionPoint Anchor { get; }

    public SelectionPoint Focus { get; }

    public bool WholeLines { get; }

    /// <summary>True when the anchor or the focus is no longer in the rows, or both are the same point (not whole lines).</summary>
    public bool IsEmpty { get; }

    private bool Partial => _start == _end && !WholeLines;

    /// <summary>The selected part of <paramref name="line"/>'s text column; null when it is not selected.</summary>
    public (int Start, int Length)? RangeOf(BufferLine line)
    {
        if (IsEmpty || !_index.TryGetValue(line, out int i) || i < _start || i > _end) return null;
        int length = BufferRows.TextColumn(line).Length;
        if (!Partial) return (0, length);
        int from = Math.Clamp(_startChar, 0, length), to = Math.Clamp(_endChar, 0, length);
        return (from, to - from);
    }

    /// <summary>What goes to the clipboard: the fragment within one line, or the whole formatted lines; "" when empty.</summary>
    public string CopyText(TimeZoneInfo? zone = null)
    {
        if (IsEmpty) return "";
        if (Partial)
        {
            var line = ((LineRow)Rows[_start]).Line;
            var (from, length) = RangeOf(line)!.Value;
            return BufferRows.TextColumn(line).Substring(from, length);
        }
        var lines = new List<string>(_end - _start + 1);
        for (int i = _start; i <= _end; i++)
            if (Rows[i] is LineRow r) lines.Add(LineText.ForCopy(r.Line, zone));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The run of non-space characters around <paramref name="index"/> (the one before it at the end); (index, 0) on a space.</summary>
    public static (int Start, int Length) WordAt(string text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        int at = index == text.Length ? index - 1 : index;
        if (at < 0 || char.IsWhiteSpace(text[at])) return (index, 0);
        int start = at, end = at + 1;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return (start, end - start);
    }
}
