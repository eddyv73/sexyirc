using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class CtcpResponderTests
{
    private const string Ver = "SexyIRC 0.1.0 · github.com/eddyv73/sexyirc";
    private readonly ManualTimeProvider _t = new();
    private CtcpResponder R() => new(_t, Ver);

    [Fact] public void Version() => Assert.Equal(("VERSION", Ver), R().Reply("VERSION", ""));
    [Fact] public void Ping_Echoes() => Assert.Equal(("PING", "12345"), R().Reply("PING", "12345"));
    [Fact] public void ClientInfo() => Assert.Equal(("CLIENTINFO", "ACTION CLIENTINFO PING TIME VERSION"), R().Reply("CLIENTINFO", ""));
    [Fact] public void Unknown_NoReply() => Assert.Null(R().Reply("FINGER", ""));

    [Fact]
    public void Time_IsLocalInvariantFormat()
    {
        var reply = R().Reply("TIME", "");
        Assert.Equal("TIME", reply!.Value.Command);
        Assert.Matches(@"^[A-Z][a-z]{2} [A-Z][a-z]{2} \d{2} \d{2}:\d{2}:\d{2} \d{4}$", reply.Value.Args);
    }

    [Fact]
    public void RateLimit_ThreePerTenSeconds()
    {
        var r = R();
        for (int i = 0; i < 3; i++) Assert.NotNull(r.Reply("VERSION", ""));
        Assert.Null(r.Reply("VERSION", ""));
        _t.Advance(TimeSpan.FromSeconds(10));
        Assert.NotNull(r.Reply("VERSION", ""));
    }

    [Fact]
    public void Window_IsSliding()
    {
        var r = R();
        for (int i = 0; i < 3; i++) Assert.NotNull(r.Reply("VERSION", ""));
        _t.Advance(TimeSpan.FromSeconds(5));
        Assert.Null(r.Reply("VERSION", ""));
        _t.Advance(TimeSpan.FromSeconds(5));
        Assert.NotNull(r.Reply("VERSION", ""));
    }

    [Theory]
    [InlineData("a\u0001b")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void Ping_HostilePayload_NoReply(string payload) => Assert.Null(R().Reply("PING", payload));

    [Fact]
    public void Ping_LongPayload_IsTruncated() =>
        Assert.Equal(("PING", new string('x', 100)), R().Reply("PING", new string('x', 400)));

    [Fact]
    public void ReplyLine_StripsControlChars() =>
        Assert.Equal("VERSION de bob: ab", CtcpResponder.ReplyLine("bob", "VERSION", "a\u0001\r\nb"));

    [Fact]
    public void UnknownRequests_DoNotCountTowardsLimit()
    {
        var r = R();
        for (int i = 0; i < 5; i++) Assert.Null(r.Reply("FINGER", ""));
        Assert.NotNull(r.Reply("VERSION", ""));
    }

    [Fact] public void AppInfo_CtcpVersion_Format() =>
        Assert.Matches(@"^SexyIRC \d+\.\d+\.\d+ · github\.com/eddyv73/sexyirc$", AppInfo.CtcpVersion);
}
