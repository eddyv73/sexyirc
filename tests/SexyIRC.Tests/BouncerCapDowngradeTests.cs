using SexyIRC.Bouncer.Downstream;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class BouncerCapDowngradeTests
{
    private const string Prefixes = "~&@%+";
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static IReadOnlySet<string> Caps(params string[] caps) => new HashSet<string>(caps);

    private static IrcMessage Parse(string line) => IrcMessageParser.Parse(line);

    [Fact]
    public void Away_DroppedWithoutCap() =>
        Assert.Null(DownstreamSession.Downgrade(Parse(":bob!b@h AWAY :fuera"), None, Prefixes));

    [Fact]
    public void Away_KeptWithCap()
    {
        var m = DownstreamSession.Downgrade(Parse(":bob!b@h AWAY :fuera"), Caps("away-notify"), Prefixes);
        Assert.NotNull(m);
        Assert.Equal("AWAY", m.Command);
        Assert.Equal(["fuera"], m.Parameters);
    }

    [Fact]
    public void ExtendedJoin_TrimmedWithoutCap()
    {
        var m = DownstreamSession.Downgrade(Parse(":bob!b@h JOIN #lobby acct :Bob"), None, Prefixes);
        Assert.NotNull(m);
        Assert.Equal(["#lobby"], m.Parameters);
    }

    [Fact]
    public void ExtendedJoin_KeptWithCap()
    {
        var m = DownstreamSession.Downgrade(Parse(":bob!b@h JOIN #lobby acct :Bob"), Caps("extended-join"), Prefixes);
        Assert.Equal(["#lobby", "acct", "Bob"], m!.Parameters);
    }

    [Fact]
    public void Names_HighestPrefixOnlyWithoutMultiPrefix()
    {
        var m = DownstreamSession.Downgrade(Parse(":srv 353 nova = #lobby :@+bob +carol dave"), None, Prefixes);
        Assert.Equal("@bob +carol dave", m!.Parameters[^1]);
        Assert.Equal(["nova", "=", "#lobby"], m.Parameters.Take(3));
    }

    [Fact]
    public void Names_UntouchedWithMultiPrefix()
    {
        var m = DownstreamSession.Downgrade(Parse(":srv 353 nova = #lobby :@+bob +carol"), Caps("multi-prefix"), Prefixes);
        Assert.Equal("@+bob +carol", m!.Parameters[^1]);
    }

    [Fact]
    public void Account_DroppedWithoutCap() =>
        Assert.Null(DownstreamSession.Downgrade(Parse(":bob!b@h ACCOUNT acct"), None, Prefixes));

    [Fact]
    public void OtherLines_Unchanged()
    {
        var m = Parse(":bob!b@h PRIVMSG #lobby :hola");
        Assert.Same(m, DownstreamSession.Downgrade(m, None, Prefixes));
    }
}
