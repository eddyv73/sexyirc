using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionCtcpTests
{
    private const string Req = ":bob!b@h PRIVMSG nova :\x01VERSION\x01";
    private static int Notices(SessionHarness h) => h.Sent.Count(s => s.StartsWith("NOTICE bob :\x01VERSION SexyIRC ", StringComparison.Ordinal));

    [Fact]
    public async Task Request_IsAnswered_AndShownInServerBuffer()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Receive(Req);
        Assert.Equal(1, Notices(h));
        Assert.Contains("CTCP VERSION de bob", h.Texts(h.Session.ServerBuffer));
    }

    [Fact]
    public async Task HistoryRequest_IsNeverAnswered()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Receive(":srv BATCH +h1 chathistory nova");
        h.Receive("@batch=h1 " + Req);
        h.Receive(":srv BATCH -h1");
        Assert.Empty(h.Sent);
        Assert.DoesNotContain("CTCP VERSION de bob", h.Texts(h.Session.ServerBuffer));
    }

    [Fact]
    public async Task FourthRequestInTenSeconds_IsIgnored()
    {
        var h = await SessionHarness.ConnectedAsync();
        for (int i = 0; i < 4; i++) h.Receive(Req);
        Assert.Equal(3, Notices(h));
    }

    [Fact]
    public async Task Flood_DroppedRequests_AreNotShown()
    {
        var h = await SessionHarness.ConnectedAsync();
        for (int i = 0; i < 5; i++)
        {
            h.Receive(Req);
            h.Time.Advance(TimeSpan.FromMilliseconds(200));
        }
        Assert.Equal(3, Notices(h));
        Assert.Equal(3, h.Texts(h.Session.ServerBuffer).Count(t => t == "CTCP VERSION de bob"));
    }

    [Fact]
    public async Task LimitSurvivesReconnect()
    {
        var h = await SessionHarness.ConnectedAsync();
        for (int i = 0; i < 3; i++) h.Receive(Req);
        await h.ReconnectAsync();
        h.Receive(Req);
        Assert.Equal(3, Notices(h));
    }

    [Fact]
    public async Task Reply_ShownLegibly()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var chan = h.Buffer("#lobby");
        h.Session.ActiveBuffer = () => chan;
        h.Receive(":bob!b@h NOTICE nova :\x01VERSION irssi\x01");
        Assert.Contains("VERSION de bob: irssi", h.Texts(chan));
        Assert.DoesNotContain("VERSION de bob: irssi", h.Texts(h.Session.ServerBuffer));
    }

    [Fact]
    public async Task OwnEchoedCtcp_IsNeitherAnsweredNorShown()
    {
        var h = await SessionHarness.ConnectedAsync();
        // echo-message: our own request and reply come back with us as the sender.
        h.Receive(":nova!u@h PRIVMSG bob :\x01VERSION\x01");
        h.Receive(":nova!u@h NOTICE bob :\x01VERSION SexyIRC 0.1.0\x01");
        h.Receive(":nova!u@h PRIVMSG nova :\x01VERSION\x01");
        Assert.Empty(h.Sent);
        Assert.DoesNotContain(h.Texts(h.Session.ServerBuffer), t => t.Contains("VERSION"));
    }
}
