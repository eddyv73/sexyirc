using System.ComponentModel;
using SexyIRC.App.Model;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class BufferTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private static BufferLine Line(LineKind kind = LineKind.Message, string text = "hi", bool self = false,
        bool history = false, bool mention = false, int sec = 0)
        => new(T0.AddSeconds(sec), kind, "bob", text, self, history, mention);

    private static Buffer NewBuffer() => new("net", "#chan", BufferKind.Channel);

    [Fact]
    public void Add_WhenClosed_CountsUnreadForOthersOnly()
    {
        var b = NewBuffer();
        b.Add(Line());
        b.Add(Line(LineKind.Action));
        b.Add(Line(LineKind.Notice));
        b.Add(Line(self: true));
        b.Add(Line(LineKind.Join));
        b.Add(Line(LineKind.Part));
        b.Add(Line(LineKind.Message, mention: true));
        Assert.Equal(4, b.Unread);
        Assert.True(b.HasMention);
    }

    [Fact]
    public void Add_WhenOpen_DoesNotCountUnread()
    {
        var b = NewBuffer();
        b.IsOpen = true;
        b.Add(Line(mention: true));
        Assert.Equal(0, b.Unread);
        Assert.False(b.HasMention);
    }

    [Fact]
    public void IsOpen_ClearsUnreadAndMention_AndRaisesChanges()
    {
        var b = NewBuffer();
        b.Add(Line(mention: true));
        var changed = new List<string?>();
        b.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        b.IsOpen = true;
        Assert.Equal(0, b.Unread);
        Assert.False(b.HasMention);
        Assert.Contains(nameof(Buffer.IsOpen), changed);
        Assert.Contains(nameof(Buffer.Unread), changed);
        Assert.Contains(nameof(Buffer.HasMention), changed);
    }

    [Fact]
    public void Add_BeyondMaxLines_DropsOldest()
    {
        var b = NewBuffer();
        b.IsOpen = true;
        for (var i = 1; i <= Buffer.MaxLines + 1; i++)
            b.Add(Line(text: $"m{i}"));
        Assert.Equal(Buffer.MaxLines, b.Lines.Count);
        Assert.Equal("m2", b.Lines[0].Text);
        Assert.Equal($"m{Buffer.MaxLines + 1}", b.Lines[^1].Text);
    }

    [Fact]
    public void Topic_RaisesPropertyChanged()
    {
        var b = NewBuffer();
        var changed = new List<string?>();
        b.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        b.Topic = "hello";
        Assert.Equal("hello", b.Topic);
        Assert.Contains(nameof(Buffer.Topic), changed);
    }

    [Fact]
    public void History_TracksCountAndSince_AndMarkHistoryRead_Collapses()
    {
        var b = NewBuffer();
        var changed = new List<string?>();
        b.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        b.Add(Line(history: true, sec: 1));
        b.Add(Line(history: true, sec: 2));
        b.Add(Line(history: true, sec: 3));
        Assert.Equal(3, b.HistoryCount);
        Assert.Equal(T0.AddSeconds(1), b.HistorySince);
        Assert.False(b.HistoryCollapsed);
        Assert.Contains(nameof(Buffer.HistoryCount), changed);
        Assert.Contains(nameof(Buffer.HistorySince), changed);

        b.MarkHistoryRead();
        Assert.True(b.HistoryCollapsed);
        Assert.Equal(0, b.Unread);
        Assert.Contains(nameof(Buffer.HistoryCollapsed), changed);
    }

    [Fact]
    public void History_NewReplayAfterLiveLines_StartsNewRunAndUncollapses()
    {
        var b = NewBuffer();
        b.Add(Line(history: true, sec: 1));
        b.Add(Line(history: true, sec: 2));
        b.MarkHistoryRead();
        b.Add(Line(sec: 3));
        Assert.True(b.HistoryCollapsed);
        b.Add(Line(history: true, sec: 10));
        Assert.Equal(1, b.HistoryCount);
        Assert.Equal(T0.AddSeconds(10), b.HistorySince);
        Assert.False(b.HistoryCollapsed);
    }

    [Theory]
    [InlineData("nova: hola", true)]
    [InlineData("hola nova,", true)]
    [InlineData("@nova", true)]
    [InlineData("Nova!", true)]
    [InlineData("nova", true)]
    [InlineData("novaX", false)]
    [InlineData("xnova", false)]
    [InlineData("nova_", false)]
    [InlineData("novas nova", true)]
    [InlineData("nothing here", false)]
    public void IsMention_UsesNickBoundaries(string text, bool expected)
        => Assert.Equal(expected, Buffer.IsMention(text, "nova"));

    [Fact]
    public void IsMention_EmptyNick_IsFalse()
        => Assert.False(Buffer.IsMention("anything", ""));

    [Fact]
    public void FromLogLines_DoNotCountUnreadNorStartHistory()
    {
        var b = new Buffer("homelab", "#lobby", BufferKind.Channel);
        b.Add(new BufferLine(DateTimeOffset.UtcNow, LineKind.Message, "alice", "vieja", false, false, false, FromLog: true));
        Assert.Equal(0, b.Unread);
        Assert.Equal(0, b.HistoryCount);
        Assert.Equal(0, b.FirstUnreadOrder);
    }

    [Fact]
    public void LineAdded_RaisedForEveryLine()
    {
        var b = new Buffer("homelab", "#lobby", BufferKind.Channel);
        var seen = new List<string>();
        b.LineAdded += (_, l) => seen.Add(l.Text);
        b.Add(Line(text: "uno")); b.Add(Line(text: "dos"));
        Assert.Equal(["uno", "dos"], seen);
    }

    [Fact]
    public void FirstUnreadOrder_IsSetOnFirstUnreadAndClearedWhenRead()
    {
        var a = new Buffer("homelab", "#lobby", BufferKind.Channel);
        var d = new Buffer("homelab", "#dev", BufferKind.Channel);
        a.Add(Line(text: "uno")); d.Add(Line(text: "dos")); a.Add(Line(text: "tres"));
        Assert.True(a.FirstUnreadOrder > 0 && a.FirstUnreadOrder < d.FirstUnreadOrder);
        a.IsOpen = true;
        Assert.Equal(0, a.FirstUnreadOrder);
        d.Clear();
        Assert.Equal(0, d.FirstUnreadOrder);
    }
}
