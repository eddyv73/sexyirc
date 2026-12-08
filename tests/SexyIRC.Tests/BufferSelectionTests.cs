using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class BufferSelectionTests
{
    static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("t-6", TimeSpan.FromHours(-6), "t-6", "t-6");
    static readonly DateTimeOffset T = new(2026, 11, 27, 20, 3, 0, TimeSpan.Zero);
    static BufferLine M(string nick, string text) => new(T, LineKind.Message, nick, text, false, false, false);
    readonly BufferLine _a = M("alice", "hola a todos");
    readonly BufferLine _join = new(T, LineKind.Join, "bob", "bob entró a #lobby", false, false, false);
    readonly BufferLine _b = M("bob", "buenas");
    List<BufferRow> Rows() => [new LineRow(_a), new LiveRow(), new LineRow(_join), new LineRow(_b)];

    [Fact] public void SingleLine_CopiesTheSelectedText()
    {
        var s = new BufferSelection(Rows(), new(_a, 5), new(_a, 12));
        Assert.Equal("a todos", s.CopyText(Zone));
        Assert.Equal((5, 7), s.RangeOf(_a));
        Assert.Null(s.RangeOf(_b));
    }

    [Fact] public void SeveralLines_CopyWholeFormattedLines_SkippingSeparators()
    {
        var s = new BufferSelection(Rows(), new(_b, 2), new(_a, 3));        // de abajo hacia arriba
        Assert.Equal(string.Join(Environment.NewLine,
            "14:03 <alice> hola a todos", "14:03 --> bob entró a #lobby", "14:03 <bob> buenas"), s.CopyText(Zone));
        Assert.DoesNotContain("│", s.CopyText(Zone));
        Assert.Equal((0, "buenas".Length), s.RangeOf(_b));
    }

    [Fact] public void WholeLine_CopiesFormatted() =>
        Assert.Equal("14:03 <bob> buenas", new BufferSelection(Rows(), new(_b, 0), new(_b, 0), wholeLines: true).CopyText(Zone));

    [Fact] public void SamePoint_IsEmpty() => Assert.True(new BufferSelection(Rows(), new(_a, 3), new(_a, 3)).IsEmpty);

    [Fact] public void TwoIdenticalLines_AreToldApartByReference()
    {
        var x = M("bob", "ok");
        var y = M("bob", "ok");                                     // igual por valor, otra instancia
        var s = new BufferSelection([new LineRow(x), new LineRow(y)], new(x, 0), new(y, 2));
        Assert.Equal(string.Join(Environment.NewLine, "14:03 <bob> ok", "14:03 <bob> ok"), s.CopyText(Zone));
        Assert.False(new BufferSelection([new LineRow(x), new LineRow(y)], new(x, 1), new(y, 1)).IsEmpty);   // puntos en líneas distintas
        Assert.NotNull(s.RangeOf(x)); Assert.NotNull(s.RangeOf(y));
    }

    [Fact] public void LineGoneFromRows_IsEmpty_AndCopyIsEmpty()   // Review Focus 5
    {
        var s = new BufferSelection([new LineRow(_b)], new(_a, 0), new(_b, 3));
        Assert.True(s.IsEmpty);
        Assert.Equal("", s.CopyText(Zone));
    }

    [Theory]
    [InlineData("hola a todos", 1, 0, 4)]
    [InlineData("mira https://example.org/x?y=1 ya", 10, 5, 25)]
    [InlineData("hola a todos", 4, 4, 0)]          // sobre un espacio: nada
    [InlineData("hola", 4, 0, 4)]                   // al final: la última palabra
    public void WordAt_RunOfNonSpace(string text, int index, int start, int length) =>
        Assert.Equal((start, length), BufferSelection.WordAt(text, index));
}
