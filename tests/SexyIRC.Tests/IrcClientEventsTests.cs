using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcClientEventsTests
{
    private readonly List<string> sent = [];

    private IrcClient Create()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add);
        c.StartRegistration();
        c.Receive(":srv 001 nova :Welcome");
        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":srv 353 nova = #lobby :bob carol nova");
        return c;
    }

    [Fact]
    public void NonAsciiDigitCommand_IsNotNumeric_AndDoesNotThrow()
    {
        var c = Create();
        // Arabic-Indic digits: char.IsDigit is true for them, int.Parse is not.
        Assert.False(IrcMessageParser.Parse(":srv \u0661\u0662\u0663 nova :x").IsNumeric);
        int numerics = 0;
        c.NumericReply += (_, _) => numerics++;
        c.Receive(":srv \u0661\u0662\u0663 nova :x");
        Assert.Equal(0, numerics);
    }

    [Fact]
    public void Kick_Other_RemovesMember()
    {
        var c = Create();
        KickEventArgs? ev = null;
        c.Kicked += (_, e) => ev = e;
        c.Receive(":bob!b@h KICK #lobby carol :fuera");
        Assert.NotNull(ev);
        Assert.Equal("#lobby", ev.Channel);
        Assert.Equal("bob", ev.Kicker);
        Assert.Equal("carol", ev.Nick);
        Assert.Equal("fuera", ev.Reason);
        Assert.False(c.GetChannel("#lobby")!.TryGet("carol", out _));
    }

    [Fact]
    public void Kick_Self_RemovesChannel()
    {
        var c = Create();
        c.Receive(":bob!b@h KICK #lobby nova");
        Assert.Null(c.GetChannel("#lobby"));
    }

    [Fact]
    public void Invite_RaisesEvent()
    {
        var c = Create();
        InviteEventArgs? ev = null;
        c.Invited += (_, e) => ev = e;
        c.Receive(":bob!b@h INVITE nova :#dev");
        Assert.NotNull(ev);
        Assert.Equal("bob", ev.Inviter);
        Assert.Equal("bob!b@h", ev.InviterMask);
        Assert.Equal("#dev", ev.Channel);
    }

    [Fact]
    public void Ctcp_Request_RaisesEvent_AndSendsNothing()
    {
        var c = Create();
        sent.Clear();
        CtcpEventArgs? ev = null;
        c.CtcpReceived += (_, e) => ev = e;
        c.Receive(":bob!b@h PRIVMSG nova :\u0001VERSION\u0001");
        Assert.NotNull(ev);
        Assert.False(ev.IsReply);
        Assert.Equal("VERSION", ev.Command);
        Assert.Equal("bob", ev.Sender);
        Assert.DoesNotContain(sent, l => l.StartsWith("NOTICE"));
        Assert.Empty(sent);
    }

    [Fact]
    public void Ctcp_Reply_IsReply()
    {
        var c = Create();
        CtcpEventArgs? ev = null;
        c.CtcpReceived += (_, e) => ev = e;
        c.Receive(":bob!b@h NOTICE nova :\u0001VERSION x\u0001");
        Assert.NotNull(ev);
        Assert.True(ev.IsReply);
        Assert.Equal("x", ev.Args);
    }

    [Fact]
    public void Ctcp_InHistoryBatch_IsHistory()
    {
        var c = Create();
        CtcpEventArgs? ev = null;
        c.CtcpReceived += (_, e) => ev = e;
        c.Receive(":srv BATCH +h chathistory nova");
        c.Receive("@batch=h :bob!b@h PRIVMSG nova :\u0001VERSION\u0001");
        Assert.NotNull(ev);
        Assert.True(ev.IsHistory);
    }

    [Fact]
    public void Action_StillChatMessage()
    {
        var c = Create();
        ChatMessageEventArgs? msg = null;
        int ctcp = 0;
        c.ChatMessage += (_, e) => msg = e;
        c.CtcpReceived += (_, _) => ctcp++;
        c.Receive(":bob!b@h PRIVMSG #lobby :\u0001ACTION baila\u0001");
        Assert.NotNull(msg);
        Assert.True(msg.IsAction);
        Assert.Equal("baila", msg.Text);
        Assert.Equal(0, ctcp);
    }

    [Fact]
    public void UnknownNumeric_IsRaised()
    {
        var c = Create();
        NumericEventArgs? ev = null;
        c.NumericReply += (_, e) => ev = e;
        c.Receive(":srv 251 nova :There are 3 users");
        Assert.NotNull(ev);
        Assert.Equal(251, ev.Code);
    }

    [Fact]
    public void Rpl329_And333_AreConsumedSilently()
    {
        var c = Create();
        int count = 0;
        c.NumericReply += (_, _) => count++;
        c.Receive(":srv 329 nova #lobby 1700000000");
        c.Receive(":srv 333 nova #lobby alice!a@h 1700000000");
        Assert.Equal(0, count);
    }

    [Fact]
    public void Nick433_AfterWelcome_DoesNotRename()
    {
        var c = Create();
        NumericEventArgs? ev = null;
        c.NumericReply += (_, e) => ev = e;
        sent.Clear();
        c.Receive(":srv 433 nova bob :in use");
        Assert.DoesNotContain("NICK nova_", sent);
        Assert.Equal("nova", c.Nick);
        Assert.Equal(433, ev?.Code);
    }

    [Fact]
    public void Nick433_BeforeWelcome_Retries()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add);
        c.StartRegistration();
        c.Receive(":srv 433 * nova :in use");
        Assert.Contains("NICK nova_", sent);
    }

    [Fact]
    public void Away_SelfAndOthers()
    {
        var c = Create();
        var events = new List<AwayEventArgs>();
        c.AwayChanged += (_, e) => events.Add(e);
        c.Receive(":srv 306 nova :You have been marked as being away");
        Assert.True(c.IsAway);
        Assert.True(events[^1].IsSelf);
        c.Receive(":srv 305 nova :You are no longer marked as being away");
        Assert.False(c.IsAway);

        c.Receive(":bob!b@h AWAY :comiendo");
        Assert.True(c.GetChannel("#lobby")!.TryGet("bob", out var bob));
        Assert.True(bob.IsAway);
        Assert.Equal("comiendo", events[^1].Message);
        c.Receive(":bob!b@h AWAY");
        Assert.False(bob.IsAway);
    }

    [Fact]
    public void HostOf_TracksPrefixes()
    {
        var c = Create();
        c.Receive(":bob!b@bob.example PRIVMSG #lobby :hola");
        Assert.Equal("bob.example", c.HostOf("BOB"));
        c.Receive(":bob!b@bob.example NICK robert");
        Assert.Null(c.HostOf("bob"));
        Assert.Equal("bob.example", c.HostOf("robert"));
        c.Receive(":robert!b@bob.example QUIT :bye");
        Assert.Null(c.HostOf("robert"));
    }

    [Fact]
    public void ChatMessage_CarriesSourceMask()
    {
        var c = Create();
        ChatMessageEventArgs? msg = null;
        c.ChatMessage += (_, e) => msg = e;
        c.Receive(":bob!b@bob.example PRIVMSG #lobby :hola");
        Assert.Equal("bob!b@bob.example", msg?.SourceMask);
    }

    [Fact]
    public void SendNotice_And_Ctcp_Senders()
    {
        var c = Create();
        var msgs = new List<ChatMessageEventArgs>();
        c.ChatMessage += (_, e) => msgs.Add(e);
        sent.Clear();
        c.SendNotice("bob", "hola");
        c.SendCtcp("bob", "PING", "1");
        c.SendCtcpReply("bob", "VERSION", "x");
        Assert.Equal(["NOTICE bob :hola", "PRIVMSG bob :\u0001PING 1\u0001", "NOTICE bob :\u0001VERSION x\u0001"], sent);
        Assert.Single(msgs);
        Assert.True(msgs[0].IsNotice);
    }

    [Theory]
    [InlineData(":srv 376 nova :End of /MOTD command.")]
    [InlineData(":srv 422 nova :MOTD File is missing")]
    public void Ready_OncePerRegistration(string end)
    {
        var c = Create();
        int ready = 0;
        c.Ready += (_, _) => ready++;
        c.Receive(end);
        c.Receive(end);
        Assert.Equal(1, ready);
        c.StartRegistration();
        c.Receive(":srv 001 nova :Welcome");
        c.Receive(end);
        Assert.Equal(2, ready);
    }
}
