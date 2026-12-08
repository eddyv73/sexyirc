using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class SessionKickInviteTests
{
    private static async Task<SessionHarness> LobbyAsync()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 353 nova = #lobby :nova bob carol");
        h.Receive(":srv 366 nova #lobby :End of /NAMES list.");
        return h;
    }

    [Fact]
    public async Task KickOther_AddsLineAndUpdatesList()
    {
        var h = await LobbyAsync();
        h.Receive(":bob!b@h KICK #lobby carol :spam");
        var b = h.Buffer("#lobby");
        Assert.Equal(LineKind.Kick, b.Lines[^1].Kind);
        Assert.Equal("bob echó a carol (spam)", b.Lines[^1].Text);
        Assert.DoesNotContain(h.Session.UsersOf(b), u => u.Nick == "carol");
        Assert.True(b.IsJoined);
    }

    [Fact]
    public async Task KickSelf_MarksOutOfChannel()
    {
        var h = await LobbyAsync();
        h.Receive(":bob!b@h KICK #lobby nova :spam");
        var b = h.Buffer("#lobby");
        Assert.Contains(b, h.Session.Buffers);
        Assert.False(b.IsJoined);
        Assert.Null(b.Modes);
        Assert.Empty(h.Session.UsersOf(b));
        Assert.Equal("(fuera del canal)", UiText.HeaderModes(b));
        Assert.Equal("bob echó a nova (spam)", b.Lines[^1].Text);
    }

    [Fact]
    public async Task KickSelf_NoAutoRejoin()
    {
        var h = await LobbyAsync();
        h.Receive(":bob!b@h KICK #lobby nova :spam");
        Assert.DoesNotContain(h.Sent, s => s.StartsWith("JOIN #lobby", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TypingWhileOut_Warns_AndSendsNothing()
    {
        var h = await LobbyAsync();
        h.Receive(":bob!b@h KICK #lobby nova :spam");
        var b = h.Buffer("#lobby");
        h.Session.Send(b, "hola");
        Assert.DoesNotContain(h.Sent, s => s.StartsWith("PRIVMSG", StringComparison.Ordinal));
        Assert.Equal("no estás en #lobby · /join #lobby para volver", b.Lines[^1].Text);
    }

    [Fact]
    public async Task Rejoin_ClearsOutState()
    {
        var h = await LobbyAsync();
        h.Receive(":bob!b@h KICK #lobby nova :spam");
        h.Receive(":nova!u@h JOIN #lobby");
        var b = h.Buffer("#lobby");
        Assert.True(b.IsJoined);
        Assert.NotEqual("(fuera del canal)", UiText.HeaderModes(b));
    }

    [Fact]
    public async Task Invite_GoesToActiveBufferOfNetwork()
    {
        var h = await LobbyAsync();
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":bob!b@h INVITE nova #dev");
        var last = h.Buffer("#lobby").Lines[^1];
        Assert.Equal(LineKind.System, last.Kind);
        Assert.Equal("bob te invita a #dev — /join #dev", last.Text);
    }

    [Fact]
    public async Task Invite_WhenOtherNetworkActive_GoesToServerBuffer()
    {
        var h = await LobbyAsync();
        var other = await h.AddNetworkAsync("otra");
        h.Manager.Active = other.ServerBuffer;
        h.Receive(":bob!b@h INVITE nova #dev");
        Assert.Equal("bob te invita a #dev — /join #dev", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Rpl324_ForUnknownChannel_GoesToActiveBuffer()
    {
        var h = await LobbyAsync();
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 324 nova #otro +nt");
        Assert.Equal("modos de #otro: +nt", h.Buffer("#lobby").Lines[^1].Text);

        var other = await h.AddNetworkAsync("otra");
        h.Manager.Active = other.ServerBuffer;
        h.Receive(":srv 324 nova #otro +nt");
        Assert.Equal("modos de #otro: +nt", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public void PromptWhere_WhenOut_AddsHint()
    {
        var b = new Buffer("homelab", "#lobby", BufferKind.Channel);
        Assert.Equal("@homelab:#lobby · fuera", UiText.PromptWhere(b));
        b.IsJoined = true;
        Assert.Equal("@homelab:#lobby", UiText.PromptWhere(b));
    }
}
