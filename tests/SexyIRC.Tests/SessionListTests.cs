using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionListTests
{
    [Fact]
    public async Task List_StreamsEntries_UntilEnd()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var l = h.Session.RequestList("");
        Assert.Equal(["LIST"], h.Sent);
        int changes = 0;
        l.Changed += (_, _) => changes++;
        h.Receive(":srv 321 nova Channel :Users  Name");
        h.Receive(":srv 322 nova #lobby 3 :[+nt] bienvenidos");
        Assert.Equal((1, true), (l.Count, l.Loading));
        h.Receive(":srv 323 nova :End of /LIST");
        Assert.False(l.Loading);
        Assert.Equal("bienvenidos", l.View("", ChannelSort.Name)[0].Topic);
        Assert.Equal(2, changes);
        Assert.DoesNotContain(h.Session.ServerBuffer.Lines, x => x.Text.Contains("bienvenidos", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Filter_UsesElistMask_WhenAdvertised()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Receive(":srv 005 nova ELIST=CMNTU :are supported");
        h.Session.RequestList("dev");
        Assert.Equal(["LIST *dev*"], h.Sent);
    }

    [Fact]
    public async Task Filter_WithoutElist_AsksForAll_FiltersInClient()
    {
        var h = await SessionHarness.ConnectedAsync();
        var l = h.Session.RequestList("dev");
        Assert.Equal(["LIST"], h.Sent);
        Assert.Equal("dev", l.InitialFilter);
    }

    [Fact]
    public async Task WhileLoading_DoesNotAskAgain()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        var first = h.Session.RequestList("");
        Assert.Same(first, h.Session.RequestList(""));
        Assert.Equal(["LIST"], h.Sent);
        Assert.Equal("la lista ya se está cargando", h.Buffer("#lobby").Lines[^1].Text);
    }

    [Fact]
    public async Task UnrequestedReplies_AreDropped()
    {
        var h = await SessionHarness.ConnectedAsync();
        int before = h.Session.ServerBuffer.Lines.Count;
        h.Receive(":srv 321 nova Channel :Users  Name");
        h.Receive(":srv 322 nova #dev 4 :otro cliente");
        h.Receive(":srv 323 nova :End of /LIST");
        Assert.Equal(before, h.Session.ServerBuffer.Lines.Count);
        Assert.Null(h.Session.Listing);
    }

    [Fact]
    public async Task RepliesAfterTheEnd_AreDropped()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(QueuedUi: true));
        var l = h.Session.RequestList("");
        h.Receive(":srv 323 nova :End of /LIST");
        h.Receive(":srv 322 nova #dev 4 :otro cliente");   // the drain has not run yet: only the ended guard stops it
        h.Pump();
        Assert.Equal((0, false), (l.Count, l.Loading));
    }

    [Fact]
    public async Task DrainLostToAReconnect_DoesNotBlockTheNextList()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(QueuedUi: true));
        h.Session.RequestList("");
        h.Receive(":srv 322 nova #old 1 :x");              // drain queued, not run
        await h.Session.DisconnectAsync();
        h.Pump();                                           // the stale drain is dropped by PostFor
        await h.Session.ConnectAsync();
        h.Receive(":srv 001 nova :Welcome");
        h.Pump();
        var l = h.Session.RequestList("");
        h.Receive(":srv 322 nova #lobby 3 :hola");
        h.Receive(":srv 323 nova :End of /LIST");
        h.Pump();
        Assert.Equal((1, false), (l.Count, l.Loading));
        Assert.Equal("#lobby", l.View("", ChannelSort.Name)[0].Name);
    }

    [Fact]
    public async Task DroppedConnection_CompletesTheListing()
    {
        var h = await SessionHarness.ConnectedAsync();
        var l = h.Session.RequestList("");
        h.Client.SimulateDisconnect("conexión perdida");
        Assert.NotEqual(SessionState.Connected, h.Session.State);
        Assert.False(l.Loading);
    }

    [Theory]
    [InlineData(":srv 263 nova LIST :Please wait a while and try again")]
    [InlineData(":srv 416 nova LIST :Output too large, truncated")]
    public async Task RefusedList_EndsOurListing_AndShowsTheServerTextOnce(string line)
    {
        var h = await SessionHarness.ConnectedAsync();
        var l = h.Session.RequestList("");
        h.Receive(line);
        Assert.False(l.Loading);
        Assert.Equal(1, h.Session.ServerBuffer.Lines.Count(x => x.Text.Contains("LIST", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(":srv 263 nova WHO :Please wait a while and try again")]
    [InlineData(":srv 416 nova WHO :Output too large, truncated")]
    public async Task RefusedOtherCommand_LeavesOurListingLoading(string line)
    {
        var h = await SessionHarness.ConnectedAsync();
        var l = h.Session.RequestList("");
        h.Receive(line);
        Assert.True(l.Loading);
        h.Receive(":srv 263 nova list :Please wait a while and try again");
        Assert.False(l.Loading);
    }

    [Fact]
    public async Task TryAgain_WithoutOurList_ShowsAsAnyNumeric()
    {
        var h = await SessionHarness.ConnectedAsync();
        h.Receive(":srv 263 nova LIST :Please wait a while and try again");
        Assert.Contains(h.Session.ServerBuffer.Lines, x => x.Text.Contains("LIST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Disconnect_CompletesTheListing()
    {
        var h = await SessionHarness.ConnectedAsync();
        var l = h.Session.RequestList("");
        await h.Session.DisconnectAsync();
        Assert.False(l.Loading);
    }

    [Fact]
    public async Task Command_RaisesThePanelRequest()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        ChannelListing? got = null;
        p.ChannelListRequested += (_, r) => got = r.Listing;
        p.Execute(h.Buffer("#lobby"), "/list dev");
        Assert.Equal("dev", got!.InitialFilter);
    }

    [Fact]
    public async Task Command_WithoutClient_DoesNotRaiseThePanelRequest()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        int raised = 0;
        p.ChannelListRequested += (_, _) => raised++;
        await h.Session.DisconnectAsync();
        p.Execute(h.Session.ServerBuffer, "/list");
        Assert.Equal(0, raised);
    }
}
