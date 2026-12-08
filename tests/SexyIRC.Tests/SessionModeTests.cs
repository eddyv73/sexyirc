using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionModeTests
{
    private static async Task<SessionHarness> LobbyAsync()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 353 nova = #lobby :nova bob carol");
        h.Receive(":srv 366 nova #lobby :End of /NAMES list.");
        return h;
    }

    [Fact]
    public async Task Op_UpdatesNickListImmediately()
    {
        var h = await LobbyAsync();
        var b = h.Buffer("#lobby");
        int changed = 0;
        h.Session.UsersChanged += (_, _) => changed++;

        h.Receive(":alice!a@h MODE #lobby +o bob");

        var users = h.Session.UsersOf(b);
        Assert.Equal("bob", users[0].Nick);
        Assert.True(users[0].IsOp);
        Assert.True(changed > 0);
    }

    [Fact]
    public async Task Mode_AddsEventLine()
    {
        var h = await LobbyAsync();
        h.Receive(":alice!a@h MODE #lobby +o bob");
        var last = h.Buffer("#lobby").Lines[^1];
        Assert.Equal(LineKind.Mode, last.Kind);
        Assert.Equal("alice da op a bob", last.Text);
    }

    [Fact]
    public async Task Rpl324_SetsHeaderWithoutLine()
    {
        var h = await LobbyAsync();
        var b = h.Buffer("#lobby");
        int lines = b.Lines.Count;
        h.Receive(":srv 324 nova #lobby +nt");
        Assert.Equal("+nt", b.Modes);
        Assert.Equal(lines, b.Lines.Count);
    }

    [Fact]
    public async Task Rpl324_ArrivingLaterThroughOldBouncer_StillSetsHeader()
    {
        var h = await LobbyAsync();
        h.Receive(":nova!u@h JOIN #dev");   // the burst through the old bouncer carries no 324
        Assert.Contains("MODE #dev", h.Sent);
        var b = h.Buffer("#dev");
        Assert.Null(b.Modes);
        int lines = b.Lines.Count;
        h.Receive(":srv 324 nova #dev +nt");
        Assert.Equal("+nt", b.Modes);
        Assert.Equal(lines, b.Lines.Count);
    }

    [Fact]
    public async Task UserMode_GoesToServerBuffer()
    {
        var h = await LobbyAsync();
        h.Receive(":nova MODE nova :+i");
        Assert.Equal("nova pone modo +i", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Rpl324_ForChannelWithoutBuffer_GoesToServerBuffer()
    {
        var h = await LobbyAsync();
        h.Receive(":srv 324 nova #otro +nt");
        Assert.Equal("modos de #otro: +nt", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Rpl324_ForBufferNotJoined_PrintsLine()
    {
        var h = await LobbyAsync();
        h.Receive(":alice!a@h KICK #lobby nova :fuera");
        var b = h.Buffer("#lobby");
        h.Receive(":srv 324 nova #lobby +nt");
        Assert.Equal("modos de #lobby: +nt", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Null(b.Modes);
    }

    [Fact]
    public async Task Drop_MarksChannelsNotJoined_UntilJoinArrives()
    {
        var h = await LobbyAsync();
        h.Receive(":nova!u@h JOIN #dev");
        h.Receive(":srv 324 nova #dev +nt");
        var dev = h.Buffer("#dev");
        Assert.True(dev.IsJoined);
        Assert.Equal("+nt", dev.Modes);

        await h.ReconnectAsync();
        Assert.False(dev.IsJoined);
        Assert.Null(dev.Modes);
        Assert.False(h.Buffer("#lobby").IsJoined);

        h.Receive(":nova!u@h JOIN #dev");
        Assert.True(dev.IsJoined);
    }

    [Fact]
    public async Task CaseMapping_CopiedToBuffers()
    {
        var h = await LobbyAsync();
        h.Receive(":srv 005 nova CASEMAPPING=ascii :are supported by this server");
        Assert.Equal(CaseMapping.Ascii, h.Session.CaseMapping);
        Assert.Equal(CaseMapping.Ascii, h.Buffer("#lobby").CaseMapping);
        Assert.Equal(CaseMapping.Ascii, h.Session.ServerBuffer.CaseMapping);
    }

    [Fact]
    public async Task Harness_Reconnect_ReplacesClientKeepsSession()
    {
        var h = await LobbyAsync();
        var old = h.Client;
        await h.ReconnectAsync();
        Assert.NotSame(old, h.Client);
        Assert.Equal(SessionState.Connected, h.Session.State);
        h.Receive(":nova!u@h JOIN #dev");
        Assert.Contains("MODE #dev", h.Sent);
        Assert.DoesNotContain(h.Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Harness_AddNetwork_AddsConnectedSession()
    {
        var h = await LobbyAsync();
        var beta = await h.AddNetworkAsync("beta");
        Assert.Equal(2, h.Manager.Sessions.Count);
        Assert.Equal(SessionState.Connected, beta.State);
    }
}
