using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcClientCapTests
{
    private readonly List<string> sent = [];
    private readonly List<ChatMessageEventArgs> events = [];

    private IrcClient Create(string? saslAccount = null)
    {
        var options = new IrcConnectionOptions
        {
            Host = "irc.example.org",
            Nick = "nova",
            SaslAccount = saslAccount,
            SaslPassword = saslAccount is null ? null : "secreto",
        };
        var c = new IrcClient(options, sent.Add);
        c.ChatMessage += (_, e) => events.Add(e);
        c.StartRegistration();
        return c;
    }

    private static void NegotiateCaps(IrcClient c, string caps)
    {
        c.Receive($":srv CAP * LS :{caps}");
        c.Receive($":srv CAP * ACK :{caps}");
    }

    [Fact]
    public void Registration_SendsCapLs302First()
    {
        Create();
        Assert.Equal("CAP LS 302", sent[0]);
    }

    [Fact]
    public void Registration_RequestsCapLsAndOnlyAvailableCaps()
    {
        var c = Create(saslAccount: "nova");
        c.Receive(":srv CAP * LS :server-time sasl message-tags");
        Assert.Contains("CAP REQ :server-time message-tags sasl", sent);
    }

    [Fact]
    public void Registration_WithoutSaslAccount_DoesNotRequestSasl()
    {
        var c = Create();
        c.Receive(":srv CAP * LS :server-time sasl=PLAIN,EXTERNAL message-tags");
        Assert.Contains("CAP REQ :server-time message-tags", sent);
    }

    [Fact]
    public void CapLs_Multiline_RequestsAfterFinalLine()
    {
        var c = Create();
        c.Receive(":srv CAP * LS * :server-time");
        Assert.DoesNotContain(sent, s => s.StartsWith("CAP REQ", StringComparison.Ordinal));
        c.Receive(":srv CAP * LS :batch");
        Assert.Contains("CAP REQ :server-time batch", sent);
    }

    [Fact]
    public void CapLs_NothingUseful_SendsCapEnd()
    {
        var c = Create();
        c.Receive(":srv CAP * LS :labeled-response");
        Assert.Contains("CAP END", sent);
        Assert.DoesNotContain(sent, s => s.StartsWith("CAP REQ", StringComparison.Ordinal));
    }

    [Fact]
    public void CapAck_WithoutSasl_SendsCapEnd()
    {
        var c = Create();
        NegotiateCaps(c, "server-time echo-message");
        Assert.Contains("CAP END", sent);
        Assert.Contains("server-time", c.EnabledCaps);
        Assert.Contains("echo-message", c.EnabledCaps);
    }

    [Fact]
    public void CapAck_WithSasl_StartsAuthenticateAndEndsOnSuccess()
    {
        var c = Create(saslAccount: "nova");
        NegotiateCaps(c, "server-time sasl");
        Assert.Contains("AUTHENTICATE PLAIN", sent);
        Assert.DoesNotContain("CAP END", sent);
        c.Receive("AUTHENTICATE +");
        Assert.Contains(sent, s => s.StartsWith("AUTHENTICATE ", StringComparison.Ordinal) && s != "AUTHENTICATE PLAIN");
        c.Receive(":srv 903 nova :SASL authentication successful");
        Assert.Contains("CAP END", sent);
    }

    [Fact]
    public void CapNak_SendsCapEnd()
    {
        var c = Create();
        c.Receive(":srv CAP * LS :server-time");
        c.Receive(":srv CAP * NAK :server-time");
        Assert.Contains("CAP END", sent);
        Assert.Empty(c.EnabledCaps);
    }

    [Fact]
    public void Privmsg_UsesServerTimeTag()
    {
        var c = Create();
        c.Receive("@time=2026-10-27T10:00:00.000Z;msgid=abc123 :bob!u@h PRIVMSG #lobby :hola");
        var last = events[^1];
        Assert.Equal(DateTimeOffset.Parse("2026-10-27T10:00:00Z"), last.Time);
        Assert.Equal("abc123", last.MsgId);
        Assert.False(last.IsHistory);
        Assert.False(last.IsSelf);
    }

    [Fact]
    public void Privmsg_WithoutTimeTag_UsesNow()
    {
        var c = Create();
        var before = DateTimeOffset.UtcNow;
        c.Receive(":bob!u@h PRIVMSG #lobby :hola");
        Assert.InRange(events[^1].Time, before, DateTimeOffset.UtcNow);
        Assert.Null(events[^1].MsgId);
    }

    [Fact]
    public void Privmsg_InsideChathistoryBatch_IsHistory()
    {
        var c = Create();
        c.Receive(":srv BATCH +b1 chathistory #lobby");
        c.Receive("@batch=b1 :bob!u@h PRIVMSG #lobby :viejo");
        c.Receive(":srv BATCH -b1");
        c.Receive("@batch=b1 :bob!u@h PRIVMSG #lobby :nuevo");
        Assert.True(events[0].IsHistory);
        Assert.False(events[1].IsHistory);
    }

    [Fact]
    public void Privmsg_InsideOtherBatch_IsNotHistory()
    {
        var c = Create();
        c.Receive(":srv BATCH +n1 netsplit a.example b.example");
        c.Receive("@batch=n1 :bob!u@h PRIVMSG #lobby :x");
        Assert.False(events[0].IsHistory);
    }

    [Fact]
    public void SendMessage_WithEchoMessage_DoesNotEchoLocally()
    {
        var c = Create();
        NegotiateCaps(c, "echo-message");
        c.SendMessage("#lobby", "hola");
        c.SendAction("#lobby", "saluda");
        Assert.Contains("PRIVMSG #lobby :hola", sent);
        Assert.Empty(events);
    }

    [Fact]
    public void SendMessage_WithoutEchoMessage_EchoesLocally()
    {
        var c = Create();
        NegotiateCaps(c, "server-time");
        c.SendMessage("#lobby", "hola");
        var e = Assert.Single(events);
        Assert.True(e.IsSelf);
        Assert.Equal("nova", e.Sender);
    }

    [Fact]
    public void SelfPrivmsgToNick_GoesToRecipientConversation()
    {
        var c = Create();
        c.Receive(":nova!u@h PRIVMSG bob :hola desde el móvil");
        var last = events[^1];
        Assert.Equal("bob", last.Target);
        Assert.True(last.IsSelf);
        Assert.Equal(MessageScope.Private, last.Scope);
    }

    [Fact]
    public void PrivmsgFromOtherToMe_GoesToSenderConversation()
    {
        var c = Create();
        c.Receive(":bob!u@h PRIVMSG nova :hola");
        Assert.Equal("bob", events[^1].Target);
        Assert.False(events[^1].IsSelf);
    }

    [Fact]
    public void Isupport_LinesAreKept()
    {
        var c = Create();
        c.Receive(":srv 005 nova PREFIX=(ov)@+ CHANTYPES=# :are supported by this server");
        var line = Assert.Single(c.IsupportLines);
        Assert.Equal("005", line.Command);
    }

    [Fact]
    public void Isupport_ClearedOnNewRegistration()
    {
        var c = Create();
        c.Receive(":srv 005 nova CHANTYPES=# :are supported by this server");
        c.StartRegistration();
        Assert.Empty(c.IsupportLines);
    }

    [Fact]
    public void Welcome_SetsServerName()
    {
        var c = Create();
        c.Receive(":irc.example.org 001 nova :Welcome");
        Assert.Equal("irc.example.org", c.ServerName);
        Assert.Equal(ConnectionState.Registered, c.State);
    }

    [Fact]
    public void Welcome_AdoptsNickFromServer_ForSelfDetection()
    {
        // Through ZNC or soju (or after a collision) the server may welcome us under another nick.
        var c = Create();
        c.Receive(":srv 001 nova_ :Welcome");
        Assert.Equal("nova_", c.Nick);

        c.Receive(":nova_!u@h JOIN #lobby");
        Assert.NotNull(c.GetChannel("#lobby"));

        c.Receive(":nova_!u@h PRIVMSG bob :hi");
        var e = Assert.Single(events);
        Assert.Equal("bob", e.Target);
        Assert.True(e.IsSelf);
    }

    [Fact]
    public void SelfJoin_ToChannelAlreadyJoined_IsNotRaisedAgain()
    {
        // Ergo attaches always-on accounts to their channels itself, then echoes our autojoin too.
        var c = Create();
        var joins = new List<string>();
        c.Joined += (_, e) => joins.Add($"{e.Nick} {e.Channel}");
        c.Receive(":srv 001 nova :Welcome");

        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":nova!u@h JOIN #Lobby");
        c.Receive(":bob!u@h JOIN #lobby");

        Assert.Equal(["nova #lobby", "bob #lobby"], joins);
    }

    [Fact]
    public void SelfJoin_AfterPart_IsRaisedAgain()
    {
        var c = Create();
        var joins = new List<string>();
        c.Joined += (_, e) => joins.Add(e.Channel);
        c.Receive(":srv 001 nova :Welcome");

        c.Receive(":nova!u@h JOIN #lobby");
        c.Receive(":nova!u@h PART #lobby");
        c.Receive(":nova!u@h JOIN #lobby");

        Assert.Equal(["#lobby", "#lobby"], joins);
    }
}
