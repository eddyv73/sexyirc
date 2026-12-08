using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class IrcClientLagTests
{
    private readonly List<string> sent = [];
    private readonly ManualTimeProvider time = new();

    private IrcClient Create()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add, time);
        c.StartRegistration();
        c.Receive(":srv 001 nova :Welcome");
        return c;
    }

    [Fact]
    public void IrcClient_LagPing_PongSetsLag()
    {
        var c = Create();
        int changes = 0;
        c.LagChanged += (_, _) => changes++;
        Assert.Null(c.Lag);

        c.SendLagPing();
        string ping = sent[^1];
        Assert.StartsWith("PING :sexyirc-lag-", ping);
        string token = ping["PING :".Length..];

        time.Advance(TimeSpan.FromMilliseconds(42));
        c.Receive($":srv PONG srv :{token}");

        Assert.Equal(TimeSpan.FromMilliseconds(42), c.Lag);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Pong_TokenAsFirstParam_AlsoSetsLag()
    {
        var c = Create();
        c.SendLagPing();
        string token = sent[^1]["PING :".Length..];
        time.Advance(TimeSpan.FromMilliseconds(7));

        c.Receive($"PONG :{token}");

        Assert.Equal(TimeSpan.FromMilliseconds(7), c.Lag);
    }

    [Fact]
    public void Pong_WithForeignToken_LeavesLagUnset()
    {
        var c = Create();
        c.Receive(":srv PONG srv :something-else");
        c.Receive(":srv PONG srv :sexyirc-lag-notanumber");
        Assert.Null(c.Lag);
    }
}
