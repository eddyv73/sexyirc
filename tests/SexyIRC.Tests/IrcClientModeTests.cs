using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcClientModeTests
{
    private readonly List<string> sent = [];
    private readonly List<ModeEventArgs> events = [];

    private IrcClient Create()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add);
        c.StartRegistration();
        c.Receive(":srv 001 nova :Welcome");
        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":srv 353 nova = #lobby :bob carol nova");
        c.ModeChanged += (_, e) => events.Add(e);
        return c;
    }

    [Fact]
    public void SelfJoin_SendsModeRequest()
    {
        Create();
        Assert.Contains("MODE #lobby", sent);
    }

    [Fact]
    public void Mode_UpdatesMemberPrefixes()
    {
        var c = Create();
        c.Receive(":alice!a@h MODE #lobby +ov bob bob");
        Assert.True(c.GetChannel("#lobby")!.TryGet("bob", out var bob));
        Assert.Equal("@+", bob.Prefixes);
        c.Receive(":alice!a@h MODE #lobby -o bob");
        Assert.Equal("+", bob.Prefixes);
    }

    [Fact]
    public void Mode_RaisesEventWithSetter()
    {
        var c = Create();
        c.Receive(":alice!a@h MODE #lobby +ov bob carol");
        var e = Assert.Single(events);
        Assert.Equal("alice", e.Setter);
        Assert.True(e.IsChannel);
        Assert.False(e.IsReply);
        Assert.Equal(2, e.Changes.Count);
    }

    [Fact]
    public void Rpl324_ReplacesChannelModes()
    {
        var c = Create();
        c.Receive(":srv 324 nova #lobby +ntl 50");
        var ch = c.GetChannel("#lobby")!;
        Assert.Equal("+lnt 50", ch.DisplayModes);
        Assert.True(ch.ModesKnown);
        Assert.True(Assert.Single(events).IsReply);
    }

    [Fact]
    public void Key_IsHiddenInDisplay_ButKeptForReply()
    {
        var c = Create();
        c.Receive(":alice!a@h MODE #lobby +k clave");
        var ch = c.GetChannel("#lobby")!;
        Assert.Equal("+k", ch.DisplayModes);
        Assert.Equal(["+k", "clave"], ch.ModeParameters());
    }

    [Fact]
    public void UserMode_RaisesNonChannelEvent()
    {
        var c = Create();
        c.Receive(":nova MODE nova :+i");
        var e = Assert.Single(events);
        Assert.False(e.IsChannel);
        Assert.Equal("nova", e.Target);
        Assert.Equal([new ModeChange(true, 'i', null)], e.Changes);
    }
}
