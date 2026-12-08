using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcFormattingTests
{
    [Theory]
    [InlineData("\u0002bold\u0002 text", "bold text")]
    [InlineData("\u001Ditalic\u001D \u001Funder\u001F \u001Estrike\u001E \u0011mono\u0011", "italic under strike mono")]
    [InlineData("\u0016reverse\u000F reset", "reverse reset")]
    [InlineData("\u00034red\u0003 plain", "red plain")]
    [InlineData("\u00031,0 00 \u00030,15 15", " 00  15")]
    [InlineData("\u000304,12x", "x")]
    [InlineData("\u000399,99 99", " 99")]
    [InlineData("\u00033,text", ",text")] // comma not followed by a digit is literal text
    [InlineData("\u0004FF0000red\u0004", "red")]
    [InlineData("\u0004FF0000,00FF00both", "both")]
    [InlineData("100% plain, ñandú 🎉", "100% plain, ñandú 🎉")]
    [InlineData("", "")]
    public void StripCodes_RemovesMircFormatting(string input, string expected) =>
        Assert.Equal(expected, IrcFormatting.StripCodes(input));
}
