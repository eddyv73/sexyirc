using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcCtcpTests
{
    [Theory]
    [InlineData("\u0001VERSION\u0001", "VERSION", "")]
    [InlineData("\u0001ping 123", "PING", "123")]
    public void TryParse_Valid(string t, string c, string a)
    {
        Assert.True(IrcCtcp.TryParse(t, out var cc, out var aa));
        Assert.Equal(c, cc);
        Assert.Equal(a, aa);
    }

    [Theory]
    [InlineData("\u0001\u0001")]
    [InlineData("\u0001")]
    [InlineData("hola")]
    public void TryParse_Invalid(string t) => Assert.False(IrcCtcp.TryParse(t, out _, out _));

    [Fact]
    public void Format_WithAndWithoutArgs()
    {
        Assert.Equal("\u0001PING 5\u0001", IrcCtcp.Format("PING", "5"));
        Assert.Equal("\u0001VERSION\u0001", IrcCtcp.Format("VERSION", null));
    }
}
