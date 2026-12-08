using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionConnectTests
{
    [Fact]
    public async Task Connect_IsNotSaved_UntilAsked()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        ConnectCommand.TryParse("irc.homelab.example -tls -nick bob -join #dev", out var r, out _);
        var s = await h.Manager.ConnectTemporaryAsync(r);
        Assert.Equal("irc.homelab.example", s.Entry.Name);
        Assert.False(s.IsSaved);
        Assert.DoesNotContain(s.Entry, h.Config.Networks);
        Assert.Same(s.ServerBuffer, h.Manager.Active);
        var offer = s.ServerBuffer.Lines.Single(l => l.Action == LineAction.SaveNetwork);
        Assert.Equal("red sin guardar · [guardar red]", offer.Text);
        h.ClientOf("irc.homelab.example").Receive(":srv 001 bob :Welcome");
        Assert.Contains("JOIN #dev", h.SentOn("irc.homelab.example"));
        Assert.Contains("NICK bob", h.SentOn("irc.homelab.example"));

        Assert.True(h.Manager.SaveTemporary(s));
        Assert.True(s.IsSaved);
        Assert.Contains(s.Entry, h.Config.Networks);
        Assert.Equal("red guardada", s.ServerBuffer.Lines[^1].Text);
        Assert.False(h.Manager.SaveTemporary(s));
        Assert.Equal("esta red ya está guardada", s.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task SaveTemporary_OfAClosedSession_SavesNothing()
    {
        var h = await SessionHarness.ConnectedAsync();
        ConnectCommand.TryParse("irc.homelab.example", out var r, out _);
        var s = await h.Manager.ConnectTemporaryAsync(r);
        await h.Manager.RemoveNetworkAsync(s);
        int saves = h.Saves;
        Assert.False(h.Manager.SaveTemporary(s));
        Assert.DoesNotContain(s.Entry, h.Config.Networks);
        Assert.Equal(saves, h.Saves);
    }

    [Fact]
    public async Task Connect_NeverTouchesTheSavedConfig()
    {
        var h = await SessionHarness.ConnectedAsync();
        int saves = h.Saves;
        ConnectCommand.TryParse("irc.homelab.example", out var r, out _);
        await h.Manager.ConnectTemporaryAsync(r);
        Assert.Single(h.Config.Networks);
        Assert.Equal(saves, h.Saves);
    }

    [Fact]
    public async Task SameHostTwice_GetsANumber()
    {
        var h = await SessionHarness.ConnectedAsync();
        ConnectCommand.TryParse("irc.homelab.example", out var r, out _);
        await h.Manager.ConnectTemporaryAsync(r);
        var second = await h.Manager.ConnectTemporaryAsync(r);
        Assert.Equal("irc.homelab.example (2)", second.Entry.Name);
    }

    [Fact]
    public async Task Command_UsageAndErrors()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        var b = h.Buffer("#lobby");
        p.Execute(b, "/connect");
        Assert.Equal("Uso: /connect host [puerto] [-tls] [-nick n] [-join #c]", b.Lines[^1].Text);
        p.Execute(b, "/connect irc.homelab.example 0");
        Assert.Equal("puerto no válido: 0", b.Lines[^1].Text);
        Assert.Single(h.Manager.Sessions);
    }

    [Fact]
    public async Task Command_ConnectsATemporaryNetwork()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/connect irc.homelab.example 7000");
        Assert.Equal(2, h.Manager.Sessions.Count);
        Assert.False(h.Manager.Sessions[1].IsSaved);
        Assert.Equal(7000, h.Manager.Sessions[1].Entry.Port);
    }

    [Fact]
    public async Task ConnectFailure_GoesToTheServerBuffer()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.FailClients = true;
        ConnectCommand.TryParse("irc.homelab.example", out var r, out _);
        var s = await h.Manager.ConnectTemporaryAsync(r);
        Assert.Contains(s.ServerBuffer.Lines, l => l.Text == "no se pudo conectar");
        Assert.Single(h.Errors);
    }
}
