using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionNotifyTests
{
    // Advance también dispara el PING de lag de SessionManager (cada 30 s): se ignora.
    static List<string> NoPing(SessionHarness h) => h.Sent.Where(l => !l.StartsWith("PING", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task Ison_EverySixtySeconds_LinesInServerBuffer()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Session.AddNotify("bob");
        h.Sent.Clear();
        h.Receive(":srv 376 nova :End of /MOTD command.");                // Ready, sin MONITOR en ISUPPORT
        Assert.Equal(["ISON bob"], h.Sent);
        h.Receive(":srv 303 nova :bob");
        Assert.Equal("bob se conectó", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Equal(LineKind.System, h.Session.ServerBuffer.Lines[^1].Kind);
        h.Sent.Clear();
        h.Time.Advance(NetworkSession.NotifyInterval);
        Assert.Equal(["ISON bob"], NoPing(h));
        h.Receive(":srv 303 nova :");
        Assert.Equal("bob se desconectó", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Monitor_WhenAdvertised()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Session.AddNotify("bob");
        h.Receive(":srv 005 nova MONITOR=100 :are supported by this server");
        h.Sent.Clear();
        h.Receive(":srv 376 nova :End");
        Assert.Equal(["MONITOR + bob"], h.Sent);
        h.Receive(":srv 730 nova :bob!b@h");
        Assert.Equal("bob se conectó", h.Session.ServerBuffer.Lines[^1].Text);
        h.Sent.Clear();
        Assert.True(h.Session.RemoveNotify("bob"));
        Assert.Equal(["MONITOR - bob"], h.Sent);
        Assert.DoesNotContain(h.Sent, l => l.StartsWith("MONITOR C", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutReady_FirstTickStartsIt()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Session.AddNotify("bob");
        h.Sent.Clear();
        h.Time.Advance(NetworkSession.NotifyInterval);
        Assert.Equal(["ISON bob"], NoPing(h));
    }

    [Fact]
    public async Task Persisted_PerNetwork_AndCommands()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        var b = h.Buffer("#lobby");
        p.Execute(b, "/notify add bob");
        Assert.Equal("avisando de bob", b.Lines[^1].Text);
        Assert.Equal(["bob"], h.Config.Networks[0].Notify);
        Assert.Equal(1, h.Saves);
        p.Execute(b, "/notify add BOB");
        Assert.Equal("ya avisas de bob", b.Lines[^1].Text);
        p.Execute(b, "/notify list");
        Assert.Equal("aviso de: bob", b.Lines[^1].Text);
        p.Execute(b, "/notify del bob");
        Assert.Equal("ya no avisas de bob", b.Lines[^1].Text);
        p.Execute(b, "/notify list");
        Assert.Equal("no avisas de nadie", b.Lines[^1].Text);
    }

    [Fact]
    public async Task Disconnect_AnnouncesNothing_AndStopsTheTimer()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Session.AddNotify("bob");
        h.Receive(":srv 376 nova :End");
        h.Receive(":srv 303 nova :bob");
        await h.Session.DisconnectAsync();
        Assert.DoesNotContain(h.Session.ServerBuffer.Lines, l => l.Text == "bob se desconectó");
        h.Sent.Clear();
        h.Time.Advance(NetworkSession.NotifyInterval);
        Assert.Empty(NoPing(h));
    }

    [Fact]
    public async Task Timer_DoesNotStackAcrossReconnect()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Session.AddNotify("bob");
        await h.ReconnectAsync();
        h.Sent.Clear();
        h.Time.Advance(NetworkSession.NotifyInterval);
        Assert.Equal(["ISON bob"], NoPing(h));
    }

    [Fact]
    public async Task InvalidNick_IsRejected()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        var b = h.Buffer("#lobby");
        p.Execute(b, "/notify add #lobby");
        Assert.StartsWith("Uso:", b.Lines[^1].Text);
        Assert.Empty(h.Config.Networks[0].Notify);
    }

    [Fact]
    public async Task ForeignIson_WithNothingPending_IsIgnored()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Receive(":srv 303 nova :bob");                                  // otro cliente de la misma conexión (p. ej. ZNC) preguntó
        Assert.DoesNotContain(h.Session.ServerBuffer.Lines, l => l.Text.Contains("bob", StringComparison.Ordinal));
    }
}
