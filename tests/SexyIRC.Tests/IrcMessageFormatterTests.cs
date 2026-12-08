using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcMessageFormatterTests
{
    [Theory]
    [InlineData("PING abc")]
    [InlineData(":nick!u@h PRIVMSG #lobby :hola mundo")]
    [InlineData("@time=2026-10-27T10:00:00.000Z;msgid=x1 :n!u@h PRIVMSG #a :hi there")]
    [InlineData(":srv 005 me PREFIX=(ov)@+ CHANTYPES=# :are supported")]
    public void Format_RoundTripsParsedLine(string raw)
    {
        var m = IrcMessageParser.Parse(raw);
        Assert.Equal(raw, IrcMessageFormatter.Format(m));   // Format never uses m.Raw
    }

    [Fact]
    public void Format_EscapesTagValues() =>
        Assert.Equal(@"a\sb\:c\\d", IrcMessageFormatter.EscapeTagValue("a b;c\\d"));

    [Fact]
    public void Format_AddsColonOnlyWhenLastParamNeedsIt()
    {
        var m = new IrcMessage { Command = "JOIN", Parameters = ["#lobby"] };
        Assert.Equal("JOIN #lobby", IrcMessageFormatter.Format(m));
    }

    [Fact]
    public void Format_KeepsEmojiAndUnicode()
    {
        const string raw = ":a PRIVMSG #x :ñandú 🎉";
        Assert.Equal(raw, IrcMessageFormatter.Format(IrcMessageParser.Parse(raw)));
    }

    [Fact]
    public void Format_ColonForEmptyOrLeadingColonLastParam()
    {
        Assert.Equal("TOPIC #a :", IrcMessageFormatter.Format(new IrcMessage { Command = "TOPIC", Parameters = ["#a", ""] }));
        Assert.Equal("PRIVMSG #a ::)", IrcMessageFormatter.Format(new IrcMessage { Command = "PRIVMSG", Parameters = ["#a", ":)"] }));
    }

    [Fact]
    public void Format_TagWithoutValueHasNoEquals()
    {
        var m = new IrcMessage
        {
            Command = "PING",
            Tags = new Dictionary<string, string?> { ["a"] = null, ["b"] = "", ["c"] = "x y" },
        };
        Assert.Equal(@"@a;b;c=x\sy PING", IrcMessageFormatter.Format(m));
    }
}
