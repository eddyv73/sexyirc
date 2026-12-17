using System.ComponentModel;
using SexyIRC.App.Model;

namespace SexyIRC.App.Presentation;

/// <summary>A row of the buffer view: a line, or one of the separators around the server's history (chathistory, playback).</summary>
public abstract record BufferRow;

public sealed record LineRow(BufferLine Line) : BufferRow
{
    // Rows are compared by identity of the line, not by its content (two equal lines are two rows).
    public bool Equals(LineRow? other) => other is not null && ReferenceEquals(Line, other.Line);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Line);
}

/// <summary>"── mientras no estabas  N líneas de historial desde HH:MM ── [marcar leído]".</summary>
public sealed record HistoryHeaderRow(HistoryInfo Info) : BufferRow;

/// <summary>"── N líneas de historial · [mostrar]" in place of the hidden history.</summary>
public sealed record HistoryCollapsedRow(HistoryInfo Info) : BufferRow;

/// <summary>"── en vivo ──" after the history.</summary>
public sealed record LiveRow : BufferRow;

/// <summary>"── historial local ──" before the lines read back from the local log.</summary>
public sealed record LocalLogRow : BufferRow;

/// <summary>The changing texts of the history separators of one buffer view (one instance per view).</summary>
public sealed class HistoryInfo : INotifyPropertyChanged
{
    private string _detail = "";
    private string _collapsed = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Detail { get => _detail; private set => Set(ref _detail, value, nameof(Detail)); }
    public string Collapsed { get => _collapsed; private set => Set(ref _collapsed, value, nameof(Collapsed)); }

    public void Update(int count, DateTimeOffset? sinceLocal)
    {
        Detail = UiText.HistoryDetail(count, sinceLocal);
        Collapsed = UiText.HistoryCollapsed(count);
    }

    private void Set(ref string field, string value, string name)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public static class BufferRows
{
    /// <summary>
    /// The rows for <paramref name="lines"/>: the latest history run (the last <paramref name="historyCount"/>-long run
    /// of history lines) is preceded by its header and followed by "en vivo" once a live line comes after it; when
    /// <paramref name="collapsed"/> the run is replaced by a single collapsed row. No separators when
    /// <paramref name="historyCount"/> is 0.
    /// </summary>
    public static List<BufferRow> Build(IReadOnlyList<BufferLine> lines, int historyCount, bool collapsed, HistoryInfo info)
    {
        var rows = new List<BufferRow>(lines.Count + 3);
        if (lines.Count > 0 && lines[0].FromLog) rows.Add(new LocalLogRow());
        int start = historyCount > 0 ? LatestHistoryRunStart(lines) : -1;
        if (start < 0)
        {
            foreach (var l in lines) rows.Add(new LineRow(l));
            return rows;
        }

        int end = start;
        while (end < lines.Count && lines[end].IsHistory) end++;

        for (int i = 0; i < start; i++) rows.Add(new LineRow(lines[i]));
        if (collapsed)
            rows.Add(new HistoryCollapsedRow(info));
        else
        {
            rows.Add(new HistoryHeaderRow(info));
            for (int i = start; i < end; i++) rows.Add(new LineRow(lines[i]));
        }
        if (end < lines.Count) rows.Add(new LiveRow());
        for (int i = end; i < lines.Count; i++) rows.Add(new LineRow(lines[i]));
        return rows;
    }

    /// <summary>Index of the first line of the last run of history lines, -1 when there is none.</summary>
    public static int LatestHistoryRunStart(IReadOnlyList<BufferLine> lines)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            if (!lines[i].IsHistory) continue;
            while (i > 0 && lines[i - 1].IsHistory) i--;
            return i;
        }
        return -1;
    }

    /// <summary>Above this many removals plus additions, <see cref="Sync"/> gives up (a new collection is cheaper).</summary>
    public const int MaxSyncChanges = 64;

    /// <summary>
    /// Makes <paramref name="target"/> equal to <paramref name="rows"/> with few collection changes: the lines dropped
    /// at the front (the buffer's cap) are removed wherever they are among the separators, the common prefix is kept
    /// and the rest replaced (appending in the usual case). Returns false, leaving <paramref name="target"/> in an
    /// unspecified state, when that would take more than <paramref name="maxChanges"/> changes; the caller then
    /// replaces the whole collection.
    /// </summary>
    public static bool Sync(IList<BufferRow> target, IReadOnlyList<BufferRow> rows, int maxChanges = MaxSyncChanges)
    {
        // Lines dropped by the cap: the line rows of target before the first line row still shown.
        LineRow? firstLine = null;
        foreach (var r in rows)
            if (r is LineRow l) { firstLine = l; break; }
        if (firstLine is not null)
        {
            int at = IndexOf(target, firstLine);
            if (at > 0)
            {
                int changes = 0;
                for (int i = at - 1; i >= 0; i--)
                {
                    if (target[i] is not LineRow) continue;
                    if (++changes > maxChanges) return false;
                    target.RemoveAt(i);
                }
            }
        }

        int p = 0;
        while (p < target.Count && p < rows.Count && target[p].Equals(rows[p])) p++;
        if ((target.Count - p) + (rows.Count - p) > maxChanges) return false;
        for (int i = target.Count - 1; i >= p; i--) target.RemoveAt(i);
        for (int i = p; i < rows.Count; i++) target.Add(rows[i]);
        return true;
    }

    private static int IndexOf(IList<BufferRow> target, BufferRow row)
    {
        for (int i = 0; i < target.Count; i++)
            if (target[i].Equals(row)) return i;
        return -1;
    }

    /// <summary>What goes in the nick column: the nick, "*" for actions, "-->" "&lt;--" "--" for events.</summary>
    public static string NickColumn(BufferLine l) => l.Kind switch
    {
        LineKind.Message => l.Nick,
        LineKind.Action => "*",
        LineKind.Notice => $"-{l.Nick}-",
        LineKind.Join => "-->",
        LineKind.Part or LineKind.Quit or LineKind.Kick => "<--",
        _ => "--",
    };

    /// <summary>The text column: the message ("nick acción" for actions).</summary>
    public static string TextColumn(BufferLine l) => l.Kind == LineKind.Action ? $"{l.Nick} {l.Text}" : l.Text;

    /// <summary>The mIRC styled runs of <see cref="TextColumn"/> (empty without codes), shifted like the column for actions.</summary>
    public static IReadOnlyList<MircSpan> TextSpans(BufferLine l)
    {
        if (l.Formatted is not { } raw) return [];
        int shift = l.Kind == LineKind.Action ? l.Nick.Length + 1 : 0;
        return MircFormat.Parse(raw).Spans.Select(s => s with { Start = s.Start + shift }).ToList();
    }

    /// <summary>Joins, parts, quits, nick and topic changes and system lines are drawn as muted events.</summary>
    public static bool IsEvent(BufferLine l) => l.Kind is not (LineKind.Message or LineKind.Action or LineKind.Notice);
}
