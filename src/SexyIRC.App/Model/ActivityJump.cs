namespace SexyIRC.App.Model;

/// <summary>Which buffer with unread activity ⌘J / Alt+A jumps to.</summary>
public static class ActivityJump
{
    /// <summary>
    /// The next buffer with unread lines, never a server buffer nor the active one. Mentions and queries come first,
    /// then channels; within each group the one whose unread run began earliest, ties in tree order. Null if none.
    /// </summary>
    public static Buffer? Next(SessionManager s) =>
        s.AllBuffers
            .Where(b => b.Kind != BufferKind.Server && b != s.Active && b.Unread > 0)
            .Select((b, i) => (b, i))
            .OrderBy(x => x.b.HasMention || x.b.Kind == BufferKind.Query ? 0 : 1)
            .ThenBy(x => x.b.FirstUnreadOrder)
            .ThenBy(x => x.i)
            .Select(x => x.b)
            .FirstOrDefault();
}
