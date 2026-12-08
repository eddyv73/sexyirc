using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionNumericTests
{
    [Fact]
    public async Task Error_GoesToActiveBufferOfNetwork()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 474 nova #dev :Cannot join channel (+b)");
        var last = h.Buffer("#lobby").Lines[^1];
        Assert.Equal(LineKind.System, last.Kind);
        Assert.Equal("#dev: no puedes entrar (estás baneado)", last.Text);
    }

    [Fact]
    public async Task Error_WhenOtherNetworkActive_GoesToServerBuffer()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var other = await h.AddNetworkAsync("otra");
        h.Manager.Active = other.ServerBuffer;
        h.Receive(":srv 403 nova #nada :No such channel");
        Assert.Equal("#nada: no existe ese canal", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Unknown_GoesToServerBuffer_WithoutTarget()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 251 nova :There are 3 users");
        Assert.Equal("There are 3 users", h.Session.ServerBuffer.Lines[^1].Text);
    }

    private static void Whois(SessionHarness h)
    {
        h.Receive(":srv 311 nova bob b host.example * :Bob Real");
        h.Receive(":srv 318 nova bob :End of /WHOIS list");
    }

    [Fact]
    public async Task Whois_GoesToOpenQuery()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var q = h.Session.OpenQuery("bob");
        h.Manager.Active = h.Buffer("#lobby");
        Whois(h);
        Assert.Equal(["bob · b@host.example · Bob Real"], h.Texts(q));
        Assert.All(q.Lines, l => Assert.Equal(LineKind.System, l.Kind));
    }

    [Fact]
    public async Task Whois_WithoutQuery_GoesToActive()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        Whois(h);
        Assert.Equal("bob · b@host.example · Bob Real", h.Buffer("#lobby").Lines[^1].Text);
    }

    [Fact]
    public async Task Away301_WhenMessagingAwayUser_ShowsInQuery()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var q = h.Session.OpenQuery("bob");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 301 nova bob :comiendo");
        Assert.Equal("bob está ausente: comiendo", q.Lines[^1].Text);
    }
}
