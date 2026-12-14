using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class JoinPartFilterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static BufferLine L(LineKind kind, string nick, int minute, bool self = false) =>
        new(T0.AddMinutes(minute), kind, nick, $"{kind} {nick}", self, false, false);

    [Fact]
    public void QuietPeople_EventsHidden_SpeakersAndSelfShown()
    {
        var lines = new List<BufferLine>
        {
            L(LineKind.Join, "lurker", 0),
            L(LineKind.Message, "bob", 1),
            L(LineKind.Join, "nova", 2, self: true),
            L(LineKind.Part, "bob", 5),                // bob spoke 4 min before: shown
            L(LineKind.Quit, "lurker", 6),
            L(LineKind.Nick, "lurker", 7),
            L(LineKind.Topic, "carol", 8),             // not a join/part: always shown
        };
        var shown = JoinPartFilter.Apply(lines);
        Assert.Equal(["Message bob", "Join nova", "Part bob", "Topic carol"], shown.Select(l => l.Text));
    }

    [Fact]
    public void SpokeLongAgo_Hidden()
    {
        var lines = new List<BufferLine> { L(LineKind.Message, "bob", 0), L(LineKind.Quit, "bob", 11) };
        Assert.Equal(["Message bob"], JoinPartFilter.Apply(lines).Select(l => l.Text));
    }

    [Fact]
    public void JoinShows_WhenTheNickSpeaksSoonAfter()
    {
        var lines = new List<BufferLine>
        {
            L(LineKind.Join, "ana", 0),
            L(LineKind.Message, "Ana", 3),
            L(LineKind.Join, "late", 0),
            L(LineKind.Message, "late", 15),
        };
        Assert.Equal(["Join ana", "Message Ana", "Message late"], JoinPartFilter.Apply(lines).Select(l => l.Text));
    }

    [Fact]
    public void NothingToHide_SameList()
    {
        var lines = new List<BufferLine> { L(LineKind.Message, "bob", 0) };
        Assert.Same(lines, JoinPartFilter.Apply(lines));
    }

    [Fact]
    public void Netsplit_ThousandsOfLines_IsLinear()
    {
        var lines = new List<BufferLine>();
        for (int i = 0; i < 2000; i++) lines.Add(L(LineKind.Join, $"u{i}", 0));
        for (int i = 0; i < 2000; i++) lines.Add(L(LineKind.Quit, $"u{i}", 1));
        lines.Add(L(LineKind.Message, "bob", 2));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var shown = JoinPartFilter.Apply(lines);
        Assert.Equal(["Message bob"], shown.Select(l => l.Text));
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
    }
}
