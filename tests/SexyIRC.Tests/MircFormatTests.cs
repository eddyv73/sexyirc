using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class MircFormatTests
{
    [Fact] public void Bold_Toggles()
    {
        var t = MircFormat.Parse("a \u0002negrita\u0002 b");
        Assert.Equal("a negrita b", t.Plain);
        Assert.Equal([new MircSpan(2, 7, new MircStyle(true, false, false, false, false, false, null, null))], t.Spans);
    }

    [Fact] public void Colors_FgAndBg_AndResetByBareColor()
    {
        var t = MircFormat.Parse("\u00034,1rojo\u0003 nada");
        Assert.Equal("rojo nada", t.Plain);
        Assert.Single(t.Spans);
        Assert.Equal((0, 4, 4, 1), (t.Spans[0].Start, t.Spans[0].Length, t.Spans[0].Style.Fg, t.Spans[0].Style.Bg));
    }

    [Fact] public void Reset_EndsEverything()
    {
        var t = MircFormat.Parse("\u0002\u001D\u001F\u001E\u0016x\u000Fy");
        Assert.Equal("xy", t.Plain);
        var s = Assert.Single(t.Spans);
        Assert.Equal((0, 1), (s.Start, s.Length));
        Assert.True(s.Style is { Bold: true, Italic: true, Underline: true, Strike: true, Reverse: true });
    }

    [Fact] public void Color99_IsDefault() => Assert.Empty(MircFormat.Parse("\u000399x").Spans);

    [Theory]
    [InlineData("fin\u0003")]
    [InlineData("\u00031,")]
    [InlineData("\u00031,x")]
    [InlineData("\u000312345")]
    [InlineData("\u0003,5x")]
    [InlineData("\u0004FF0000,00FF00hex\u0004 y")]
    [InlineData("\u0011mono\u0011 \u0016inv")]
    [InlineData("")]
    public void Plain_MatchesStripCodes(string raw) =>
        Assert.Equal(IrcFormatting.StripCodes(raw), MircFormat.Parse(raw).Plain);

    [Fact] public void DigitsAfterColor_AreText()
    {
        var t = MircFormat.Parse("\u000312345");
        Assert.Equal("345", t.Plain);
        Assert.Equal(12, t.Spans[0].Style.Fg);
    }
}
