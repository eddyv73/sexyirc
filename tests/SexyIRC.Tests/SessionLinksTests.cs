using SexyIRC.App.Presentation;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionLinksTests
{
    [Fact]
    public async Task OpenChannel_Existing_Activates()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Manager.OpenChannel(h.Session, "#LOBBY");
        Assert.Same(h.Buffer("#lobby"), h.Manager.Active);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task OpenChannel_New_JoinsThenActivatesWhenItArrives()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Manager.OpenChannel(h.Session, "#dev");
        Assert.Equal(["JOIN #dev"], h.Sent);
        h.Receive(":nova!u@h JOIN #dev");
        Assert.Same(h.Buffer("#dev"), h.Manager.Active);
    }

    [Fact]
    public async Task OpenChannel_Kicked_RejoinsAndActivates()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Receive(":alice!a@h KICK #dev nova :fuera");
        h.Manager.OpenChannel(h.Session, "#dev");
        Assert.Same(h.Buffer("#dev"), h.Manager.Active);
        Assert.Equal(["JOIN #dev"], h.Sent);
    }

    [Fact]
    public async Task OpenChannel_Disconnected_SaysSo()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        await h.Session.DisconnectAsync();
        h.Manager.OpenChannel(h.Session, "#dev");
        Assert.Equal(UiText.NotConnected, h.Buffer("#lobby").Lines[^1].Text);
    }

    [Theory]
    [InlineData(":srv 474 nova #dev :Cannot join channel (+b)")]
    [InlineData(":srv 473 nova #DEV :Cannot join channel (+i)")]
    [InlineData(":srv 470 nova #dev #dev-overflow :Forwarding to another channel")]
    public async Task OpenChannel_RefusedJoin_LaterJoinIsNotActivated(string refusal)
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Manager.OpenChannel(h.Session, "#dev");
        h.Receive(refusal);
        h.Receive(":nova!u@h JOIN #dev");
        Assert.Same(h.Buffer("#lobby"), h.Manager.Active);
    }

    [Fact]
    public async Task OpenChannel_RefusalForAnotherChannel_KeepsWaiting()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Manager.OpenChannel(h.Session, "#dev");
        h.Receive(":srv 474 nova #other :Cannot join channel (+b)");
        h.Receive(":nova!u@h JOIN #dev");
        Assert.Same(h.Buffer("#dev"), h.Manager.Active);
    }

    [Fact]
    public async Task OpenChannel_JoinAfter30s_IsNotActivated()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Manager.OpenChannel(h.Session, "#dev");
        h.Time.Advance(TimeSpan.FromSeconds(31));
        h.Receive(":nova!u@h JOIN #dev");
        Assert.Same(h.Buffer("#lobby"), h.Manager.Active);
    }
}
