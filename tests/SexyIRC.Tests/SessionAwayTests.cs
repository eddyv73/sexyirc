using SexyIRC.App.Presentation;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionAwayTests
{
    [Fact]
    public async Task Away_SendsAway_WithDefaultReason()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new SexyIRC.App.Model.CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        p.Execute(lobby, "/away");
        p.Execute(lobby, "/away comiendo");
        p.Execute(lobby, "/back");
        Assert.Equal(["AWAY :ausente", "AWAY :comiendo", "AWAY"], h.Sent);
    }

    [Fact]
    public async Task Rpl306_SetsIsAway_AndTellsUser()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 306 nova :You have been marked as being away");
        Assert.True(h.Session.IsAway);
        var lobby = h.Texts(h.Buffer("#lobby"));
        Assert.Single(lobby, "estás ausente");
        Assert.DoesNotContain(h.Texts(h.Session.ServerBuffer), t => t.Contains("marked as being away"));
    }

    [Fact]
    public async Task Rpl305_ClearsIsAway()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv 306 nova :You have been marked as being away");
        h.Receive(":srv 305 nova :You are no longer marked as being away");
        Assert.False(h.Session.IsAway);
        Assert.Single(h.Texts(h.Buffer("#lobby")), "ya no estás ausente");
        Assert.DoesNotContain(h.Texts(h.Session.ServerBuffer), t => t.Contains("no longer marked"));
    }

    [Fact]
    public async Task AwayNotify_MarksMemberAway()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":bob!b@h JOIN #lobby");
        var lobby = h.Buffer("#lobby");
        Assert.DoesNotContain(h.Session.UsersOf(lobby), u => u.IsAway);

        h.Receive(":bob!b@h AWAY :fuera");
        Assert.True(h.Session.UsersOf(lobby).Single(u => u.Nick == "bob").IsAway);
        var rows = NickRows.From(h.Session.UsersOf(lobby), "nova");
        Assert.True(rows.Single(r => r.Nick == "bob").IsAway);
        Assert.False(rows.Single(r => r.Nick == "nova").IsAway);

        h.Receive(":bob!b@h AWAY");
        Assert.False(h.Session.UsersOf(lobby).Single(u => u.Nick == "bob").IsAway);
    }

    [Fact]
    public async Task Disconnect_ClearsIsAway()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 306 nova :You have been marked as being away");
        Assert.True(h.Session.IsAway);
        await h.Session.DisconnectAsync();
        Assert.False(h.Session.IsAway);
    }

    [Fact]
    public async Task Reconnect_ClearsIsAway_UntilNew306()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":srv 306 nova :You have been marked as being away");
        Assert.True(h.Session.IsAway);
        await h.ReconnectAsync();
        Assert.False(h.Session.IsAway);
        h.Receive(":srv 306 nova :You have been marked as being away");
        Assert.True(h.Session.IsAway);
    }
}
