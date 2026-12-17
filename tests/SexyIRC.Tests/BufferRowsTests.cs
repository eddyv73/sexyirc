using System.Collections.ObjectModel;
using System.Collections.Specialized;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class BufferRowsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 0, 41, 0, TimeSpan.Zero);
    private readonly HistoryInfo info = new();

    private static BufferLine L(string text, bool history = false, LineKind kind = LineKind.Message, string nick = "bob") =>
        new(T0, kind, nick, text, false, history, false);

    private static string Describe(IEnumerable<BufferRow> rows) => string.Join(",", rows.Select(r => r switch
    {
        LineRow l => l.Line.Text,
        HistoryHeaderRow => "H",
        HistoryCollapsedRow => "C",
        LiveRow => "V",
        _ => "?",
    }));

    [Fact]
    public void NoHistory_JustLines()
    {
        var lines = new[] { L("a"), L("b") };
        Assert.Equal("a,b", Describe(BufferRows.Build(lines, 0, false, info)));
    }

    [Fact]
    public void HistoryCountZero_NoSeparatorsEvenWithHistoryLines()
    {
        var lines = new[] { L("h", history: true), L("a") };
        Assert.Equal("h,a", Describe(BufferRows.Build(lines, 0, true, info)));
    }

    [Fact]
    public void History_HeaderBeforeRun_LiveAfter()
    {
        var lines = new[] { L("join"), L("h1", true), L("h2", true), L("a") };
        Assert.Equal("join,H,h1,h2,V,a", Describe(BufferRows.Build(lines, 2, false, info)));
    }

    [Fact]
    public void History_NoLiveMarkerUntilALiveLineFollows()
    {
        var lines = new[] { L("h1", true), L("h2", true) };
        Assert.Equal("H,h1,h2", Describe(BufferRows.Build(lines, 2, false, info)));
    }

    [Fact]
    public void Collapsed_ReplacesRun()
    {
        var lines = new[] { L("join"), L("h1", true), L("h2", true), L("a") };
        Assert.Equal("join,C,V,a", Describe(BufferRows.Build(lines, 2, true, info)));
    }

    [Fact]
    public void OnlyLatestRunGetsSeparators()
    {
        var lines = new[] { L("old", true), L("a"), L("h1", true), L("b") };
        Assert.Equal("old,a,H,h1,V,b", Describe(BufferRows.Build(lines, 1, false, info)));
        Assert.Equal(2, BufferRows.LatestHistoryRunStart(lines));
    }

    [Fact]
    public void Sync_AppendsWithoutTouchingPrefix()
    {
        var a = L("a");
        var target = new ObservableCollection<BufferRow>(BufferRows.Build(new[] { a }, 0, false, info));
        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => changes.Add(e.Action);

        BufferRows.Sync(target, BufferRows.Build(new[] { a, L("b"), L("c") }, 0, false, info));

        Assert.Equal("a,b,c", Describe(target));
        Assert.Equal([NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Add], changes);
    }

    [Fact]
    public void Sync_DropsFrontRows()
    {
        var a = L("a");
        var b = L("b");
        var target = new ObservableCollection<BufferRow>(BufferRows.Build(new[] { a, b }, 0, false, info));
        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => changes.Add(e.Action);

        BufferRows.Sync(target, BufferRows.Build(new[] { b, L("c") }, 0, false, info));

        Assert.Equal("b,c", Describe(target));
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], changes);
    }

    [Fact]
    public void Sync_RebuildsWhenStructureChanges()
    {
        var lines = new[] { L("join"), L("h1", true), L("a") };
        var target = new ObservableCollection<BufferRow>(BufferRows.Build(lines, 1, false, info));
        BufferRows.Sync(target, BufferRows.Build(lines, 1, true, info));
        Assert.Equal("join,C,V,a", Describe(target));
    }

    [Fact]
    public void Sync_CappedBufferWithHistoryAtFront_OneRemoveOneAdd()
    {
        // Real buffer at its cap whose oldest lines are the history run: [H, h0…h9, V, live…].
        var buffer = new SexyIRC.App.Model.Buffer("net", "#chan", BufferKind.Channel);
        for (int i = 0; i < 10; i++) buffer.Add(L($"h{i}", history: true));
        for (int i = 0; i < SexyIRC.App.Model.Buffer.MaxLines - 10; i++) buffer.Add(L($"live{i}"));
        var target = new ObservableCollection<BufferRow>(
            BufferRows.Build(buffer.Lines, buffer.HistoryCount, buffer.HistoryCollapsed, info));
        Assert.IsType<HistoryHeaderRow>(target[0]);
        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => changes.Add(e.Action);

        buffer.Add(L("new"));                          // drops h0
        var rows = BufferRows.Build(buffer.Lines, buffer.HistoryCount, buffer.HistoryCollapsed, info);

        Assert.True(BufferRows.Sync(target, rows));
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], changes);
        Assert.Equal(rows, target);
        Assert.Equal("h1", ((LineRow)target[1]).Line.Text);
    }

    [Fact]
    public void Sync_LargeChange_ReturnsFalseForAReset()
    {
        var lines = Enumerable.Range(0, 200).Select(i => L($"l{i}", history: i < 100)).ToArray();
        var target = new ObservableCollection<BufferRow>(BufferRows.Build(lines, 100, false, info));
        Assert.False(BufferRows.Sync(target, BufferRows.Build(lines, 100, true, info)));
    }

    [Fact]
    public void LineRows_ComparedByLineIdentity()
    {
        var x = L("same");
        var y = L("same");
        Assert.Equal(new LineRow(x), new LineRow(x));
        Assert.NotEqual(new LineRow(x), new LineRow(y));
    }

    [Theory]
    [InlineData(LineKind.Message, "bob")]
    [InlineData(LineKind.Action, "*")]
    [InlineData(LineKind.Notice, "-bob-")]
    [InlineData(LineKind.Join, "-->")]
    [InlineData(LineKind.Part, "<--")]
    [InlineData(LineKind.Quit, "<--")]
    [InlineData(LineKind.Nick, "--")]
    [InlineData(LineKind.Topic, "--")]
    [InlineData(LineKind.System, "--")]
    public void NickColumn(LineKind kind, string expected) => Assert.Equal(expected, BufferRows.NickColumn(L("x", kind: kind)));

    [Fact]
    public void TextColumn_ActionPrefixesNick()
    {
        Assert.Equal("bob saluda", BufferRows.TextColumn(L("saluda", kind: LineKind.Action)));
        Assert.Equal("hola", BufferRows.TextColumn(L("hola")));
        Assert.True(BufferRows.IsEvent(L("x", kind: LineKind.Join)));
        Assert.False(BufferRows.IsEvent(L("x", kind: LineKind.Notice)));
    }

    [Fact]
    public void HistoryInfo_UpdatesTexts()
    {
        info.Update(3, T0);
        Assert.Equal("3 líneas de historial desde 00:41", info.Detail);
        Assert.Equal("── 3 líneas de historial · ", info.Collapsed);
    }

    [Fact]
    public void Build_LocalLogLines_GetSeparatorFirst()
    {
        var log1 = L("vieja1") with { FromLog = true };
        var log2 = L("vieja2") with { FromLog = true };
        var live = L("nueva");
        var rows = BufferRows.Build([log1, log2, live], 0, false, new HistoryInfo());
        Assert.IsType<LocalLogRow>(rows[0]);
        Assert.Equal([log1, log2, live], rows.OfType<LineRow>().Select(r => r.Line));
        Assert.Equal(4, rows.Count);
    }

    [Fact]
    public void Build_LocalLogThenServerHistory_BothSeparators()
    {
        var log = L("vieja") with { FromLog = true };
        var hist = L("repuesta") with { IsHistory = true };
        var rows = BufferRows.Build([log, hist, L("nueva")], 1, false, new HistoryInfo());
        Assert.Collection(rows,
            r => Assert.IsType<LocalLogRow>(r), r => Assert.IsType<LineRow>(r),
            r => Assert.IsType<HistoryHeaderRow>(r), r => Assert.IsType<LineRow>(r),
            r => Assert.IsType<LiveRow>(r), r => Assert.IsType<LineRow>(r));
    }

    [Fact]
    public void TextSpans_OffsetForActions()
    {
        var raw = "\u0002hola\u0002";
        var msg = new BufferLine(DateTimeOffset.UtcNow, LineKind.Message, "alice", "hola", false, false, false, Formatted: raw);
        var act = msg with { Kind = LineKind.Action };
        Assert.Equal(0, BufferRows.TextSpans(msg)[0].Start);
        Assert.Equal("alice ".Length, BufferRows.TextSpans(act)[0].Start);
        Assert.Empty(BufferRows.TextSpans(msg with { Formatted = null }));
    }
}
