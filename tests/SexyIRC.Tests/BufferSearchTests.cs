using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class BufferSearchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 1, 20, 0, TimeSpan.Zero);

    private static LineRow L(string text, LineKind kind = LineKind.Message, string nick = "bob") =>
        new(new BufferLine(T0, kind, nick, text, false, false, false));

    [Fact]
    public void Matches_LinesContainingTerm_IgnoringCase()
    {
        var rows = new List<BufferRow> { L("el Bouncer anda"), new LiveRow(), L("nada"), L("bouncer bouncer"), L("saluda", LineKind.Action, "bouncer") };
        Assert.Equal([0, 3, 4], BufferSearch.Matches(rows, "BOUNCER"));
        Assert.Empty(BufferSearch.Matches(rows, ""));
        Assert.Empty(BufferSearch.Matches(rows, "   "));
    }

    [Fact]
    public void Ranges_EveryOccurrence()
    {
        Assert.Equal([(0, 2), (8, 2)], BufferSearch.Ranges("Pi y la pi", "pi").Select(r => (r.Start, r.Length)));
        Assert.Equal([(0, 2), (2, 2)], BufferSearch.Ranges("aaaa", "aa").Select(r => (r.Start, r.Length)));
        Assert.Empty(BufferSearch.Ranges("hola", ""));
    }

    [Fact]
    public void Step_WrapsAround()
    {
        Assert.Equal(2, BufferSearch.Step(-1, 3, -1));   // nothing selected: ↑ starts at the newest
        Assert.Equal(0, BufferSearch.Step(-1, 3, +1));   // ↓ starts at the oldest
        Assert.Equal(1, BufferSearch.Step(2, 3, -1));
        Assert.Equal(2, BufferSearch.Step(0, 3, -1));
        Assert.Equal(0, BufferSearch.Step(2, 3, +1));
        Assert.Equal(-1, BufferSearch.Step(0, 0, +1));
    }
}
