using SexyIRC.App.Model;

namespace SexyIRC.App.Presentation;

/// <summary>
/// "ocultar entradas y salidas": in a channel, hides the joins, parts, quits and nick changes of people who did not
/// speak there within <see cref="Window"/> before the event; a join stays visible when its nick speaks within
/// <see cref="Window"/> after it. Our own events and every other line always show. Only the view is filtered: the log,
/// the lines and the mentions are untouched. Two linear passes over the lines, so rebuilding stays cheap.
/// </summary>
public static class JoinPartFilter
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private static bool IsFiltered(BufferLine l) =>
        !l.IsSelf && l.Kind is LineKind.Join or LineKind.Part or LineKind.Quit or LineKind.Nick;

    private static bool Spoke(BufferLine l) => l.Kind is LineKind.Message or LineKind.Action or LineKind.Notice;

    /// <summary><paramref name="lines"/> without the hidden events (the same list when nothing is hidden).</summary>
    public static IReadOnlyList<BufferLine> Apply(IReadOnlyList<BufferLine> lines)
    {
        bool any = false;
        foreach (var l in lines)
            if (IsFiltered(l)) { any = true; break; }
        if (!any) return lines;

        // Backward pass: the next time each nick speaks after a join (for the join to show).
        var nextSpoke = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var joinShown = new bool[lines.Count];
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var l = lines[i];
            if (Spoke(l) && l.Nick.Length > 0) nextSpoke[l.Nick] = l.Time;
            else if (l.Kind == LineKind.Join && !l.IsSelf && nextSpoke.TryGetValue(l.Nick, out var next) && next - l.Time <= Window)
                joinShown[i] = true;
        }

        // Forward pass: the last time each nick spoke before an event.
        var lastSpoke = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var shown = new List<BufferLine>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (Spoke(l) && l.Nick.Length > 0) lastSpoke[l.Nick] = l.Time;
            if (!IsFiltered(l) || joinShown[i]
                || lastSpoke.TryGetValue(l.Nick, out var last) && l.Time - last <= Window)
                shown.Add(l);
        }
        return shown;
    }
}
