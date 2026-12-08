using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcClientNamesTests
{
    private readonly List<string> sent = [];

    private IrcClient Create()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add);
        c.StartRegistration();
        c.Receive(":srv 001 nova :Welcome");
        return c;
    }

    [Fact]
    public void Names_MultiPrefix_KeepsAllPrefixesHighestFirst()
    {
        var c = Create();
        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":srv 353 nova = #lobby :+@bob nova");

        Assert.True(c.GetChannel("#lobby")!.TryGet("bob", out var bob));
        Assert.Equal("@+", bob.Prefixes);
        Assert.Equal('@', bob.Prefix);
        Assert.Equal("@+bob", bob.DisplayAll);
    }

    [Fact]
    public void Names_ForChannelNotJoined_DoesNotCreateChannel_ButRaisesNamesReceived()
    {
        var c = Create();
        var got = new List<NamesEventArgs>();
        c.NamesReceived += (_, e) => got.Add(e);
        c.Receive(":srv 353 nova = #otro :@alice bob");
        c.Receive(":srv 366 nova #otro :End of /NAMES list");

        Assert.Null(c.GetChannel("#otro"));
        var e = Assert.Single(got);
        Assert.Equal("#otro", e.Channel);
        Assert.Equal(["@alice", "bob"], e.Names);
    }

    [Fact]
    public void RequestsNewCaps_WhenOffered()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add);
        c.StartRegistration();
        c.Receive(":srv CAP * LS :multi-prefix away-notify extended-join account-notify");
        Assert.Contains("CAP REQ :multi-prefix away-notify extended-join account-notify", sent);
    }

    [Fact]
    public void ExtendedJoin_TakesChannelFromFirstParam()
    {
        var c = Create();
        var joined = new List<ChannelEventArgs>();
        c.Joined += (_, e) => joined.Add(e);
        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":bob!b@h JOIN #lobby bobacct :Bob Real");

        Assert.True(c.GetChannel("#lobby")!.TryGet("bob", out _));
        Assert.Null(c.GetChannel("bobacct"));
        Assert.Null(c.GetChannel("Bob Real"));
        Assert.Equal("#lobby", joined[^1].Channel);
    }
}
