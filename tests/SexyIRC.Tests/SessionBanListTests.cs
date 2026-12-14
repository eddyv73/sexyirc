using SexyIRC.App.Presentation;
using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionBanListTests
{
    [Fact]
    public async Task OnlyBans_WithoutChanModes()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Session.RequestBanList(h.Buffer("#lobby"));
        Assert.Equal(["MODE #lobby +b"], h.Sent);
    }

    [Fact]
    public async Task BansExceptsInvites_WhenAnnounced()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 005 nova CHANMODES=beI,k,l,imnpst :are supported");
        var l = h.Session.RequestBanList(h.Buffer("#lobby"));
        Assert.Equal(["MODE #lobby +b", "MODE #lobby +e", "MODE #lobby +I"], h.Sent);
        h.Receive(":srv 367 nova #lobby *!*@x alice!a@h 1764250000");
        h.Receive(":srv 368 nova #lobby :End of Channel Ban List");
        h.Receive(":srv 348 nova #lobby *!*@y alice 1764250000");
        h.Receive(":srv 349 nova #lobby :End");
        h.Receive(":srv 346 nova #lobby *!*@z 1764250000");          // 4 parámetros, el 4.º es solo dígitos: es la hora, sin quién
        h.Receive(":srv 347 nova #lobby :End");
        Assert.False(l.Loading);
        Assert.Equal([('b', "*!*@x", "alice"), ('e', "*!*@y", "alice"), ('I', "*!*@z", (string?)null)],
            l.Entries.Select(e => (e.Mode, e.Mask, e.SetBy)));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764250000), l.Entries[0].SetAt);
        Assert.DoesNotContain(h.Session.ServerBuffer.Lines, x => x.Text.Contains("*!*@x", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModeChanges_UpdateTheListing()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var l = h.Session.RequestBanList(h.Buffer("#lobby"));
        h.Receive(":srv 368 nova #lobby :End");
        h.Receive(":alice!a@h MODE #lobby +b *!*@x");
        Assert.Equal("alice", l.Entries.Single().SetBy);
        h.Receive(":alice!a@h MODE #lobby -b *!*@x");
        Assert.Empty(l.Entries);
    }

    [Fact]
    public async Task RemoveAndOp()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 353 nova = #lobby :@nova bob");
        h.Receive(":srv 366 nova #lobby :End");
        Assert.True(h.Session.IsOpIn(h.Buffer("#lobby")));
        h.Session.RemoveListMode(h.Buffer("#lobby"), 'e', "*!*@y");
        Assert.Equal("MODE #lobby -e *!*@y", h.Sent[^1]);
        h.Receive(":alice!a@h MODE #lobby -o nova");
        Assert.False(h.Session.IsOpIn(h.Buffer("#lobby")));
    }

    [Fact]
    public async Task UnrequestedBanReplies_ShowAsBefore()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 367 nova #lobby *!*@x alice 1764250000");
        Assert.Contains(h.Session.ServerBuffer.Lines, x => x.Text.Contains("*!*@x", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Command_InServerBuffer_NeedsAChannel()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        p.Execute(h.Session.ServerBuffer, "/banlist");
        Assert.Equal("Uso: /banlist [#canal]", h.Session.ServerBuffer.Lines[^1].Text);
        BanListing? got = null;
        p.BanListRequested += (_, r) => got = r.Listing;
        p.Execute(h.Session.ServerBuffer, "/banlist #lobby");
        Assert.Equal("#lobby", got!.Channel);
    }

    [Fact]
    public async Task Refusal_EndsTheListing_AndDisconnectCompletesIt()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 005 nova CHANMODES=beI,k,l,imnpst :are supported");
        var l = h.Session.RequestBanList(h.Buffer("#lobby"));
        h.Receive(":srv 482 nova #lobby :You're not channel operator");
        Assert.False(l.Loading);
        var l2 = h.Session.RequestBanList(h.Buffer("#lobby"));
        Assert.True(l2.Loading);
        await h.Session.DisconnectAsync();
        Assert.False(l2.Loading);
    }

    [Fact]
    public async Task Command_WithoutClient_DoesNotRaiseThePanelRequest_AndSaysNotConnected()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        int raised = 0;
        p.BanListRequested += (_, _) => raised++;
        await h.Session.DisconnectAsync();
        p.Execute(h.Buffer("#lobby"), "/banlist");
        Assert.Equal(0, raised);
        Assert.Contains(h.Buffer("#lobby").Lines, x => x.Text == UiText.NotConnected);
    }
}
