using System.Globalization;
using SexyIRC.Bouncer.Downstream;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class ReplayAndRelayTests : IAsyncLifetime
{
    private const string Net = "homelab";
    private const string Password = "secret";
    private const string Ctcp = "\u0001";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-replay-" + Guid.NewGuid().ToString("N"));
    private readonly FakeIrcServer _server = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<TlsTestClient> _clients = [];
    private readonly DateTimeOffset _base = TruncateToMs(DateTimeOffset.UtcNow.AddMinutes(-30));
    private HistoryStore _history = null!;
    private BouncerState _state = null!;
    private UpstreamSession? _upstream;
    private FakeIrcConnection _upstreamConn = null!;
    private DownstreamListener? _listener;
    private Task _upstreamRun = Task.CompletedTask;
    private Task _listenerRun = Task.CompletedTask;

    public Task InitializeAsync()
    {
        _history = new HistoryStore(Path.Combine(_dir, "history"));
        _state = BouncerState.Load(Path.Combine(_dir, "state.json"));
        return Task.CompletedTask;
    }

    /// <summary>Starts the upstream (registered as "nova", joined to #lobby) and the downstream listener.</summary>
    private async Task StartAsync(string upstreamCaps = "", string names = "nova bob", string? modes = null, params string[] beforeJoinLines)
    {
        var network = new BouncerNetwork
        {
            Name = Net,
            Host = "127.0.0.1",
            Port = _server.Port,
            Tls = false,
            Nick = "nova",
            User = "kuser",
            Channels = ["#lobby"],
        };
        var config = new BouncerConfig
        {
            Listen = new ListenConfig { Address = "127.0.0.1", Port = 0 },
            User = "nova",
            PasswordHash = PasswordHasher.Hash(Password),
            Networks = [network],
            NewClientBacklog = 3,
        };

        _upstream = new UpstreamSession(network, _history, _state);
        _upstreamRun = _upstream.StartAsync(_cts.Token);
        _upstreamConn = await _server.AcceptAsync(Timeout);
        await _upstreamConn.RegisterAsync(upstreamCaps);
        foreach (string line in beforeJoinLines) await _upstreamConn.SendAsync(line);
        await _upstreamConn.ExpectAsync(l => l == "JOIN #lobby", Timeout);
        await _upstreamConn.SendAsync(":nova!kuser@h JOIN #lobby");
        await _upstreamConn.ExpectAsync(l => l == "MODE #lobby", Timeout);
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 353 nova = #lobby :{names}");
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 366 nova #lobby :End of /NAMES list.");
        await WaitUntilAsync(() => _upstream.Client?.GetChannel("#lobby") is { UserCount: 2 });
        if (modes is not null)
        {
            await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 324 nova #lobby {modes}");
            await WaitUntilAsync(() => _upstream.Client?.GetChannel("#lobby") is { ModesKnown: true });
        }

        _listener = new DownstreamListener(config, BouncerCertificate.LoadOrCreate(_dir),
            new Dictionary<string, UpstreamSession> { [Net] = _upstream }, _history, _state);
        _listenerRun = _listener.StartAsync(_cts.Token);
    }

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        await _cts.CancelAsync();
        if (_listener is not null)
        {
            await _listenerRun.WaitAsync(Timeout);
            await _listener.DisposeAsync();
        }
        if (_upstream is not null)
        {
            await _upstreamRun.WaitAsync(Timeout);
            await _upstream.DisposeAsync();
        }
        await _server.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // ---- helpers ---------------------------------------------------------

    private static DateTimeOffset TruncateToMs(DateTimeOffset t) =>
        new(t.UtcTicks - t.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

    private static string Fmt(DateTimeOffset t) => t.UtcDateTime.ToString(HistoryStore.TimeFormat, CultureInfo.InvariantCulture);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (condition()) return;
            }
            catch (InvalidOperationException) { } // upstream state mutated concurrently; poll again
            await Task.Delay(10);
        }
        throw new TimeoutException("Condition not met in time.");
    }

    /// <summary>Stores a channel message from bob directly into history.</summary>
    private void Store(string text, DateTimeOffset time, string target = "#lobby")
    {
        var m = IrcMessageParser.Parse($"@time={Fmt(time)} :bob!b@h PRIVMSG {target} :{text}");
        Assert.True(_history.Append(Net, target, m));
    }

    /// <summary>Connects and registers as <c>nova/homelab@client</c>, reading through the end of the MOTD.</summary>
    private async Task<TlsTestClient> AttachAsync(string client, string caps)
    {
        var c = await TlsTestClient.ConnectAsync(_listener!.Port);
        _clients.Add(c);
        var lines = new List<string> { "CAP LS 302" };
        if (caps.Length > 0) lines.Add($"CAP REQ :{caps}");
        lines.AddRange([$"PASS {Password}", "NICK nova", $"USER nova/{Net}@{client} 0 * :Nova", "CAP END"]);
        await c.SendAsync([.. lines]);
        await c.ExpectAsync(l => IsCommand(l, "376"), Timeout);
        return c;
    }

    private static bool IsCommand(string line, string command) => Parse(line).Command == command;

    private static IrcMessage Parse(string line) => IrcMessageParser.Parse(line);

    private static bool IsPing(string line) => IsCommand(line, "PING");

    /// <summary>Reads through the delivery PING that follows a replay (or a live burst) and answers it.</summary>
    private static async Task<List<IrcMessage>> ReadThroughAckAsync(TlsTestClient c, bool answer = true)
    {
        var lines = await c.ReadThroughAsync(IsPing, Timeout);
        if (answer) await c.SendAsync($"PONG :{Parse(lines[^1]).Parameters[^1]}");
        return lines.Select(Parse).Where(m => m.Command is "PRIVMSG" or "NOTICE" or "BATCH").ToList();
    }

    private static async Task<List<string>> ReadForAsync(TlsTestClient c, TimeSpan duration)
    {
        var lines = new List<string>();
        var deadline = DateTime.UtcNow + duration;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return lines;
            try { lines.Add(await c.ReadLineAsync(left)); }
            catch (TimeoutException) { return lines; }
        }
    }

    /// <summary>PRIVMSG/NOTICE lines stored for <paramref name="target"/> (history also records JOINs etc.).</summary>
    private List<IrcMessage> StoredMessages(string target) =>
        _history.ReadLast(Net, target, 100).Where(m => m.Command is "PRIVMSG" or "NOTICE").ToList();

    private async Task AssertUpstreamSilentAsync() =>
        await Assert.ThrowsAsync<TimeoutException>(() => _upstreamConn.ReadLineAsync(Quiet));

    // ---- caps ------------------------------------------------------------

    private static async Task<string> CapLsAsync(TlsTestClient c)
    {
        await c.SendAsync("CAP LS 302");
        string line = await c.ExpectAsync(l => IsCommand(l, "CAP"), Timeout);
        return Parse(line).Parameters[^1];
    }

    [Fact]
    public async Task CapLs_OffersUpstreamCaps_WhenUpstreamHasThem()
    {
        await StartAsync("multi-prefix away-notify");
        var c = await TlsTestClient.ConnectAsync(_listener!.Port);
        _clients.Add(c);
        var offered = (await CapLsAsync(c)).Split(' ');
        Assert.Contains("multi-prefix", offered);
        Assert.Contains("away-notify", offered);
        Assert.DoesNotContain("extended-join", offered);
        Assert.DoesNotContain("account-notify", offered);
    }

    [Fact]
    public async Task CapLs_WithoutUpstreamCaps_OffersBaseOnly()
    {
        await StartAsync();
        var c = await TlsTestClient.ConnectAsync(_listener!.Port);
        _clients.Add(c);
        var offered = (await CapLsAsync(c)).Split(' ');
        Assert.Contains("server-time", offered);
        Assert.DoesNotContain("multi-prefix", offered);
        Assert.DoesNotContain("away-notify", offered);
    }

    [Fact]
    public async Task LiveAway_OnlyReachesClientsThatNegotiatedIt()
    {
        await StartAsync("multi-prefix away-notify");
        var a = await AttachAsync("a", "away-notify");
        var b = await AttachAsync("b", "");
        await _upstreamConn.SendAsync(":bob!b@h AWAY :fuera");
        await _upstreamConn.SendAsync(":bob!b@h PRIVMSG #lobby :marca");

        var linesA = await ReadThroughAsync(a);
        var linesB = await ReadThroughAsync(b);
        Assert.Contains(linesA, l => IsCommand(l, "AWAY") && Parse(l).Parameters[^1] == "fuera");
        Assert.DoesNotContain(linesB, l => IsCommand(l, "AWAY"));
        Assert.Contains(linesB, l => IsCommand(l, "PRIVMSG"));
    }

    private static Task<List<string>> ReadThroughAsync(TlsTestClient c) =>
        c.ReadThroughAsync(l => IsCommand(l, "PRIVMSG"), Timeout);

    // ---- replay ----------------------------------------------------------

    [Fact]
    public async Task Reconnect_ReplaysOnlyMissedMessages_WithOriginalTime()
    {
        await StartAsync();
        Store("uno", _base.AddSeconds(1));
        Store("dos", _base.AddSeconds(2));

        var first = await AttachAsync("laptop", "server-time");
        Assert.Equal(["uno", "dos"], (await ReadThroughAckAsync(first)).Select(m => m.Parameters[^1]));
        await WaitUntilAsync(() => _state.GetLastDelivered(Net, "laptop") == _base.AddSeconds(2));
        await first.SendAsync("QUIT :lid closed");
        await first.ReadUntilClosedAsync(Timeout);

        // While the laptop is away, the network keeps talking (with its own server-time).
        var t3 = _base.AddSeconds(3);
        var t4 = _base.AddSeconds(4);
        await _upstreamConn.SendAsync($"@time={Fmt(t3)} :alice!a@h PRIVMSG #lobby :tres");
        await _upstreamConn.SendAsync($"@time={Fmt(t4)} :alice!a@h PRIVMSG #lobby :cuatro");
        await WaitUntilAsync(() => _history.ReadSince(Net, "#lobby", _base.AddSeconds(2)).Count(m => m.Command == "PRIVMSG") == 2);

        var again = await AttachAsync("laptop", "server-time");
        var replayed = await ReadThroughAckAsync(again);

        Assert.Equal(["tres", "cuatro"], replayed.Select(m => m.Parameters[^1]));
        Assert.Equal([Fmt(t3), Fmt(t4)], replayed.Select(m => m.Tags["time"]));
        Assert.All(replayed, m => Assert.Equal("alice!a@h", m.Prefix));
    }

    [Fact]
    public async Task FirstConnect_ReplaysLastN()
    {
        await StartAsync();
        for (int i = 1; i <= 5; i++) Store($"m{i}", _base.AddSeconds(i));

        var client = await AttachAsync("phone", "server-time");
        var replayed = await ReadThroughAckAsync(client);

        Assert.Equal(["m3", "m4", "m5"], replayed.Select(m => m.Parameters[^1]));
        Assert.Equal(Fmt(_base.AddSeconds(3)), replayed[0].Tags["time"]);
    }

    [Fact]
    public async Task ClientWithoutServerTime_GetsTimePrefixInText()
    {
        await StartAsync();
        var t1 = _base.AddSeconds(1);
        var t2 = _base.AddSeconds(2);
        Store("hola", t1);
        Store($"{Ctcp}ACTION saluda{Ctcp}", t2);

        var client = await AttachAsync("old", "");
        var replayed = await ReadThroughAckAsync(client);

        string hm1 = t1.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        string hm2 = t2.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal([$"[{hm1}] hola", $"{Ctcp}ACTION [{hm2}] saluda{Ctcp}"], replayed.Select(m => m.Parameters[^1]));
        Assert.All(replayed, m => Assert.Empty(m.Tags));
    }

    [Fact]
    public async Task ClientWithBatch_ReceivesChathistoryBatch()
    {
        await StartAsync();
        Store("a", _base.AddSeconds(1));
        Store("b", _base.AddSeconds(2));
        Store("privado", _base.AddSeconds(3), target: "bob");

        var client = await AttachAsync("tablet", "batch server-time message-tags");
        var replayed = await ReadThroughAckAsync(client);

        var batches = replayed.Where(m => m.Command == "BATCH").ToList();
        Assert.Equal(4, batches.Count);
        foreach (string target in new[] { "#lobby", "bob" })
        {
            int open = replayed.FindIndex(m => m.Command == "BATCH" && m.Parameters is [_, "chathistory", var t] && t == target);
            Assert.True(open >= 0, $"no chathistory batch for {target}");
            string reference = replayed[open].Parameters[0];
            Assert.StartsWith("+", reference);
            string id = reference[1..];
            int close = replayed.FindIndex(m => m.Command == "BATCH" && m.Parameters[0] == "-" + id);
            Assert.True(close > open);
            var inside = replayed.GetRange(open + 1, close - open - 1);
            Assert.NotEmpty(inside);
            Assert.All(inside, m => Assert.Equal(id, m.Tags["batch"]));
            Assert.All(inside, m => Assert.True(m.Tags.ContainsKey("time")));
        }
    }

    [Fact]
    public async Task ClientDroppedMidReplay_ResumesFromLastDelivered()
    {
        await StartAsync();
        _state.SetLastDelivered(Net, "laptop", _base);
        for (int i = 1; i <= 5; i++) Store($"m{i}", _base.AddSeconds(i));

        var first = await AttachAsync("laptop", "server-time");
        await first.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout);
        await first.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout);
        first.Drop();
        await WaitUntilAsync(() => _listener!.Sessions.Count == 0);

        var again = await AttachAsync("laptop", "server-time");
        var texts = (await ReadThroughAckAsync(again)).Select(m => m.Parameters[^1]).ToList();

        Assert.InRange(texts.Count, 3, 5);
        Assert.Equal(["m3", "m4", "m5"], texts.TakeLast(3));
    }

    [Fact]
    public async Task UpstreamDown_ClientStillRegisters_GetsNoticeAndHistory()
    {
        await StartAsync();
        Store("antes de caer", _base.AddSeconds(1));
        _upstreamConn.Drop();
        await WaitUntilAsync(() => !_upstream!.IsRegistered);

        var client = await AttachAsync("laptop", "server-time");
        var lines = await client.ReadThroughAsync(IsPing, Timeout);

        int notice = lines.FindIndex(l => l.Contains($"NOTICE nova :[bouncer] {Net} desconectada, reconectando…", StringComparison.Ordinal));
        int replay = lines.FindIndex(l => l.EndsWith("PRIVMSG #lobby :antes de caer", StringComparison.Ordinal));
        Assert.True(notice >= 0, string.Join('\n', lines));
        Assert.True(replay > notice, string.Join('\n', lines));
    }

    [Theory]
    [InlineData(null, "[bouncer] homelab desconectada, reconectando…")]
    [InlineData("  ", "[bouncer] homelab desconectada, reconectando…")]
    [InlineData("Connection refused", "[bouncer] homelab desconectada, reconectando… (último error: Connection refused)")]
    [InlineData("two\r\nlines", "[bouncer] homelab desconectada, reconectando… (último error: two lines)")]
    public void UpstreamDownNotice_AddsTheLastErrorOnOneLine(string? error, string expected) =>
        Assert.Equal(expected, SexyIRC.Bouncer.Downstream.DownstreamSession.UpstreamDownNotice("homelab", error));

    [Fact]
    public async Task UpstreamDown_NoticeCarriesTheServersLastError()
    {
        await StartAsync();
        await _upstreamConn.SendAsync("ERROR :Closing Link: nova (K-Lined)");
        await _upstreamConn.SendAsync("PING :after-error");
        await _upstreamConn.ExpectAsync(l => l.StartsWith("PONG", StringComparison.Ordinal), Timeout); // ERROR was read
        _upstreamConn.Drop();
        await WaitUntilAsync(() => !_upstream!.IsRegistered);

        var client = await AttachAsync("laptop", "server-time");
        var lines = await client.ReadThroughAsync(l => l.Contains(" NOTICE nova :[bouncer] ", StringComparison.Ordinal), Timeout);

        Assert.EndsWith($"NOTICE nova :[bouncer] {Net} desconectada, reconectando… (último error: Closing Link: nova (K-Lined))",
            lines[^1], StringComparison.Ordinal);
    }

    // ---- client commands -------------------------------------------------

    [Fact]
    public async Task ClientQuit_NotForwardedUpstream()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "");

        await client.SendAsync("QUIT :me voy");
        await client.ReadUntilClosedAsync(Timeout);

        await AssertUpstreamSilentAsync();
        Assert.True(_upstream!.IsRegistered);
    }

    [Fact]
    public async Task ClientPing_AnsweredLocally()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "");

        await client.SendAsync("PING :xyz");

        Assert.EndsWith($"PONG {FakeIrcConnection.ServerName} :xyz", await client.ExpectAsync(l => IsCommand(l, "PONG"), Timeout));
        await AssertUpstreamSilentAsync();
    }

    [Fact]
    public async Task CapList_AfterRegistration_ReportsSessionCaps()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "server-time batch");

        await client.SendAsync("CAP LIST");

        var reply = Parse(await client.ExpectAsync(l => IsCommand(l, "CAP"), Timeout));
        Assert.Equal("LIST", reply.Parameters[1]);
        Assert.Equal(["batch", "server-time"], reply.Parameters[^1].Split(' ').Order());
        await AssertUpstreamSilentAsync();
    }

    [Fact]
    public async Task OtherClientCommands_AreForwardedUpstream()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "");

        await client.SendAsync("PASS again", "USER x 0 * :x", "JOIN #nuevo");

        Assert.Equal("JOIN #nuevo", await _upstreamConn.ReadLineAsync(Timeout));
    }

    // ---- relay -----------------------------------------------------------

    [Fact]
    public async Task MessageFromClientA_ReachesClientB_AndIsStored()
    {
        await StartAsync(); // upstream without echo-message: the bouncer fabricates the echo
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");

        await a.SendAsync("PRIVMSG #lobby :hola desde A");

        Assert.Equal("PRIVMSG #lobby :hola desde A", await _upstreamConn.ReadLineAsync(Timeout));
        var echo = Parse(await b.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        Assert.Equal("nova!kuser@bouncer", echo.Prefix);
        Assert.Equal(["#lobby", "hola desde A"], echo.Parameters);
        Assert.True(echo.Tags.ContainsKey("time"));

        var stored = Assert.Single(StoredMessages("#lobby"));
        Assert.Equal("nova!kuser@bouncer", stored.Prefix);
        Assert.Equal("hola desde A", stored.Parameters[^1]);
        Assert.Equal(echo.Tags["time"], stored.Tags["time"]);

        // A did not ask for echo-message, so it does not get its own line back.
        Assert.DoesNotContain(await ReadForAsync(a, Quiet), l => IsCommand(l, "PRIVMSG"));
    }

    [Fact]
    public async Task PastedIdenticalLines_FromClient_AreAllStoredAndRelayed()
    {
        await StartAsync(); // fabricated echoes: stamped by the bouncer, often in the same millisecond
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");

        await a.SendAsync(Enumerable.Repeat("PRIVMSG #lobby :pegado", 10).ToArray());
        for (int i = 0; i < 10; i++)
            Assert.Equal(["#lobby", "pegado"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);

        var got = new List<string>();
        while (got.Count < 10) got.Add(await b.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        Assert.Equal(10, StoredMessages("#lobby").Count(m => m.Parameters[^1] == "pegado"));
    }

    [Fact]
    public async Task PrivateMessageFromClient_IsStoredUnderRecipient_AndEchoedToSenderWithEchoMessage()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time echo-message");

        await a.SendAsync("PRIVMSG bob :psst");

        Assert.Equal(["bob", "psst"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        var echo = Parse(await a.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        Assert.Equal(["bob", "psst"], echo.Parameters);
        Assert.Equal("psst", Assert.Single(StoredMessages("bob")).Parameters[^1]);
    }

    [Fact]
    public async Task UpstreamEchoMessage_IsRelayedToOthers_NotFabricated()
    {
        await StartAsync(upstreamCaps: "echo-message");
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");

        await a.SendAsync("PRIVMSG #lobby :con eco");
        Assert.Equal("PRIVMSG #lobby :con eco", await _upstreamConn.ReadLineAsync(Timeout));
        await _upstreamConn.SendAsync(":nova!kuser@h PRIVMSG #lobby :con eco");

        var echo = Parse(await b.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        Assert.Equal("nova!kuser@h", echo.Prefix);
        Assert.Equal("con eco", Assert.Single(StoredMessages("#lobby")).Parameters[^1]);
        Assert.DoesNotContain(await ReadForAsync(a, Quiet), l => IsCommand(l, "PRIVMSG"));
    }

    [Fact]
    public async Task LiveUpstreamMessage_ReachesAllClients()
    {
        await StartAsync();
        Store("previo", _base.AddSeconds(1));
        var withTime = await AttachAsync("laptop", "server-time");
        var plain = await AttachAsync("phone", "");
        // Let both replays finish, so the line below arrives live (not as part of a replay).
        await ReadThroughAckAsync(withTime);
        await ReadThroughAckAsync(plain);

        await _upstreamConn.SendAsync("@msgid=abc :alice!a@h PRIVMSG #lobby :en vivo");

        var m1 = Parse(await withTime.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        var m2 = Parse(await plain.ExpectAsync(l => IsCommand(l, "PRIVMSG"), Timeout));
        Assert.Equal(["#lobby", "en vivo"], m1.Parameters);
        Assert.Equal(["time"], m1.Tags.Keys); // msgid needs message-tags
        Assert.Equal(["#lobby", "en vivo"], m2.Parameters); // live lines get no [HH:mm] prefix
        Assert.Empty(m2.Tags);
    }

    [Fact]
    public async Task LiveDelivery_AdvancesLastDeliveredOnlyWhenClientAcknowledges()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "server-time");
        var t = _base.AddSeconds(7);

        await _upstreamConn.SendAsync($"@time={Fmt(t)} :alice!a@h PRIVMSG #lobby :ack me");
        var lines = await client.ReadThroughAsync(IsPing, Timeout);
        Assert.Contains(lines, l => l.EndsWith("ack me", StringComparison.Ordinal));
        Assert.Null(_state.GetLastDelivered(Net, "laptop"));

        await client.SendAsync($"PONG :{Parse(lines[^1]).Parameters[^1]}");
        await WaitUntilAsync(() => _state.GetLastDelivered(Net, "laptop") == t);
        await AssertUpstreamSilentAsync(); // the PONG is consumed by the bouncer
    }

    [Fact]
    public async Task AckToken_InFirstPongParameter_IsAccepted()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "server-time");
        var t = _base.AddSeconds(8);

        await _upstreamConn.SendAsync($"@time={Fmt(t)} :alice!a@h PRIVMSG #lobby :ack me too");
        var lines = await client.ReadThroughAsync(IsPing, Timeout);
        string token = Parse(lines[^1]).Parameters[^1];

        // Some clients answer "PONG <token> <server>" (token first) instead of "PONG :<token>".
        await client.SendAsync($"PONG {token} sexyirc-bouncer");
        await WaitUntilAsync(() => _state.GetLastDelivered(Net, "laptop") == t);
    }

    // ---- review fixes ------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("echo-message")]
    public async Task MessageToServicesAmongSeveralTargets_IsNeverStoredNorRelayed(string upstreamCaps)
    {
        await StartAsync(upstreamCaps);
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");
        await a.SendAsync("PRIVMSG NickServ,bob :IDENTIFY hunter2", "PRIVMSG #lobby :después");
        Assert.Equal(["NickServ,bob", "IDENTIFY hunter2"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        Assert.Equal(["#lobby", "después"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        if (upstreamCaps.Length > 0)
        {
            await _upstreamConn.SendAsync(":nova!kuser@h PRIVMSG bob :IDENTIFY hunter2");     // eco por destino (Solanum)
            await _upstreamConn.SendAsync(":nova!kuser@h PRIVMSG #lobby :después");
        }
        var seen = await b.ReadThroughAsync(l => l.EndsWith("después", StringComparison.Ordinal), Timeout);
        Assert.DoesNotContain(seen, l => l.Contains("hunter2", StringComparison.Ordinal));
        Assert.Empty(StoredMessages("bob"));
        Assert.Empty(StoredMessages("nickserv,bob"));
        var files = Directory.GetFiles(Path.Combine(_dir, "history"), "*", SearchOption.AllDirectories);
        Assert.All(files, f => Assert.DoesNotContain("hunter2", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("echo-message")]
    public async Task MessageToServices_IsSentButNeverStoredNorRelayed(string upstreamCaps)
    {
        await StartAsync(upstreamCaps);
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");

        await a.SendAsync("PRIVMSG NickServ :IDENTIFY hunter2", "PRIVMSG #lobby :después");
        Assert.Equal(["NickServ", "IDENTIFY hunter2"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        Assert.Equal(["#lobby", "después"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        if (upstreamCaps.Length > 0)
        {
            await _upstreamConn.SendAsync(":nova!kuser@h PRIVMSG NickServ :IDENTIFY hunter2");
            await _upstreamConn.SendAsync(":nova!kuser@h PRIVMSG #lobby :después");
        }

        // B sees the later public message, and nothing of the IDENTIFY before it.
        var seen = await b.ReadThroughAsync(l => l.EndsWith("después", StringComparison.Ordinal), Timeout);
        Assert.DoesNotContain(seen, l => l.Contains("hunter2", StringComparison.Ordinal));
        Assert.Empty(StoredMessages("nickserv"));
        var files = Directory.GetFiles(Path.Combine(_dir, "history"), "*", SearchOption.AllDirectories);
        Assert.All(files, f => Assert.DoesNotContain("hunter2", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact]
    public async Task MessageToServicesWithHost_IsNeverStored()
    {
        await StartAsync("");
        var a = await AttachAsync("laptop", "server-time");
        await a.SendAsync("PRIVMSG NickServ@services.example :IDENTIFY hunter2", "PRIVMSG #lobby :después");
        Assert.Equal(["NickServ@services.example", "IDENTIFY hunter2"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        Assert.Equal(["#lobby", "después"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        Assert.Empty(StoredMessages("nickserv@services.example"));
        var files = Directory.GetFiles(Path.Combine(_dir, "history"), "*", SearchOption.AllDirectories);
        Assert.All(files, f => Assert.DoesNotContain("hunter2", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact]
    public async Task MessageWhileUpstreamDown_IsNotSent_AndOnlySenderIsTold()
    {
        await StartAsync();
        _upstreamConn.Drop();
        await WaitUntilAsync(() => !_upstream!.IsRegistered);
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");

        await a.SendAsync("PRIVMSG #lobby :perdido");

        await a.ExpectAsync(l => l.EndsWith($"NOTICE nova :[bouncer] {Net} desconectada; mensaje no enviado", StringComparison.Ordinal), Timeout);
        Assert.DoesNotContain(await ReadForAsync(b, Quiet), l => l.Contains("perdido", StringComparison.Ordinal));
        Assert.Empty(StoredMessages("#lobby"));
    }

    [Fact]
    public async Task UpstreamReconnect_DoesNotRelayWelcomeBurst()
    {
        await StartAsync();
        var client = await AttachAsync("laptop", "server-time");
        await client.ExpectAsync(l => IsCommand(l, "366"), Timeout); // rest of the bouncer's own burst

        _upstreamConn.Drop();
        var conn = await _server.AcceptAsync(Timeout);
        await conn.RegisterAsync(); // sends 001
        string s = FakeIrcConnection.ServerName;
        foreach (string line in new[]
                 {
                     $":{s} 002 nova :Your host is {s}", $":{s} 003 nova :created today", $":{s} 004 nova {s} v1 io mnt",
                     $":{s} 005 nova CHANTYPES=# :are supported", $":{s} 251 nova :There are 2 users",
                     $":{s} 265 nova 2 5 :Current local users", $":{s} 375 nova :- MOTD -", $":{s} 372 nova :- hola",
                     $":{s} 376 nova :End of MOTD", $":{s} 422 nova :MOTD File is missing",
                 })
            await conn.SendAsync(line);
        await conn.ExpectAsync(l => l == "JOIN #lobby", Timeout);
        await conn.SendAsync(":nova!kuser@h JOIN #lobby");

        var lines = await client.ReadThroughAsync(l => IsCommand(l, "JOIN"), Timeout);
        Assert.Equal("nova!kuser@h", Parse(lines[^1]).Prefix); // the relayed JOIN of the new connection
        Assert.DoesNotContain(lines, l => Parse(l).IsNumeric);
    }

    // ---- attach burst and private CTCP ---------------------------------------

    [Fact]
    public async Task Burst_Includes324PerChannel()
    {
        await StartAsync(modes: "+nt");
        var c = await AttachAsync("laptop", "");
        // AttachAsync read through the MOTD; the channel burst follows it.
        var lines = await c.ReadThroughAsync(l => IsCommand(l, "366"), Timeout);
        var mode = await c.ExpectAsync(l => IsCommand(l, "324"), Timeout);
        Assert.Equal(["nova", "#lobby", "+nt"], Parse(mode).Parameters);
    }

    [Fact]
    public async Task Burst_IncludesAwayState()
    {
        await StartAsync();
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 306 nova :You have been marked as being away");
        await WaitUntilAsync(() => _upstream!.Client!.IsAway);
        var c = await AttachAsync("laptop", "");
        var away = await c.ExpectAsync(l => IsCommand(l, "306"), Timeout);
        Assert.Equal("You have been marked as being away", Parse(away).Parameters[^1]);
    }

    [Theory]
    [InlineData("multi-prefix", "@+bob")]
    [InlineData("", "@bob")]
    public async Task Burst_Names_MultiPrefixOnlyWhenNegotiated(string clientCaps, string expected)
    {
        await StartAsync("multi-prefix", names: "nova @+bob");
        var c = await AttachAsync("laptop", clientCaps);
        var names = await c.ExpectAsync(l => IsCommand(l, "353"), Timeout);
        Assert.Contains(expected, Parse(names).Parameters[^1].Split(' '));
    }

    [Fact]
    public async Task ClientCtcpReply_IsSentButNotStoredNorRelayed()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");
        string reply = $"{Ctcp}VERSION SexyIRC 1.0{Ctcp}";

        await a.SendAsync($"NOTICE bob :{reply}", "PRIVMSG #lobby :despues");

        Assert.Equal(["bob", reply], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        var seen = await b.ReadThroughAsync(l => l.EndsWith("despues", StringComparison.Ordinal), Timeout);
        Assert.DoesNotContain(seen, l => l.Contains("VERSION", StringComparison.Ordinal));
        Assert.Empty(StoredMessages("bob"));
        Assert.DoesNotContain(StoredMessages("#lobby"), m => m.Parameters[^1].Contains("VERSION", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ClientCtcpReply_UpstreamEcho_IsNotStoredNorRelayed()
    {
        await StartAsync("echo-message");
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");
        string reply = $"{Ctcp}VERSION SexyIRC 1.0{Ctcp}";

        await a.SendAsync($"NOTICE bob :{reply}");
        await _upstreamConn.ReadLineAsync(Timeout);
        await _upstreamConn.SendAsync($":nova!kuser@h NOTICE bob :{reply}");
        await _upstreamConn.SendAsync(":alice!a@h PRIVMSG #lobby :despues");

        var seen = await b.ReadThroughAsync(l => l.EndsWith("despues", StringComparison.Ordinal), Timeout);
        Assert.DoesNotContain(seen, l => l.Contains("VERSION", StringComparison.Ordinal));
        Assert.Empty(StoredMessages("bob"));
    }

    [Fact]
    public async Task ClientAction_IsStillRelayedAndStored()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time");
        var b = await AttachAsync("phone", "server-time");
        await a.SendAsync($"PRIVMSG #lobby :{Ctcp}ACTION saluda{Ctcp}");
        await _upstreamConn.ReadLineAsync(Timeout);
        await b.ExpectAsync(l => l.Contains("ACTION saluda", StringComparison.Ordinal), Timeout);
        Assert.Single(StoredMessages("#lobby"));
    }

    [Fact]
    public async Task BareMode_WithModesKnown_AnsweredLocally_OnlyToAsker()
    {
        await StartAsync(modes: "+nt");
        var a = await AttachAsync("laptop", "");
        var b = await AttachAsync("phone", "");
        await a.ReadThroughAsync(l => IsCommand(l, "324"), Timeout);   // the attach burst
        await b.ReadThroughAsync(l => IsCommand(l, "324"), Timeout);

        await a.SendAsync("MODE #lobby");

        var reply = Parse(await a.ExpectAsync(l => IsCommand(l, "324"), Timeout));
        Assert.Equal(["nova", "#lobby", "+nt"], reply.Parameters);
        Assert.DoesNotContain(await ReadForAsync(b, Quiet), l => IsCommand(l, "324"));
        await a.SendAsync("MODE #lobby +m");                            // with arguments: still forwarded
        Assert.Equal("MODE #lobby +m", await _upstreamConn.ReadLineAsync(Timeout));
    }

    [Fact]
    public async Task BareMode_WithModesUnknown_IsForwarded()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "");
        await a.SendAsync("MODE #lobby");
        Assert.Equal("MODE #lobby", await _upstreamConn.ReadLineAsync(Timeout));
    }

    [Fact]
    public async Task UpstreamReplyToBouncersOwnMode_IsNotRelayed()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "");
        await _upstreamConn.SendAsync(":nova!kuser@h JOIN #dev");      // e.g. a forced join
        await _upstreamConn.ExpectAsync(l => l == "MODE #dev", Timeout);
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 324 nova #dev +s");
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 329 nova #dev 1700000000");
        await _upstreamConn.SendAsync(":alice!a@h PRIVMSG #dev :despues");

        var seen = await a.ReadThroughAsync(l => l.EndsWith("despues", StringComparison.Ordinal), Timeout);
        Assert.Contains(seen, l => IsCommand(l, "JOIN") && Parse(l).GetParam(0) == "#dev");
        Assert.DoesNotContain(seen, l => IsCommand(l, "324") || IsCommand(l, "329"));
    }

    [Fact]
    public async Task InboundCtcpRequest_IsRelayedButNotStored_ActionIs()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time");
        await _upstreamConn.SendAsync($":bob!b@h PRIVMSG nova :{Ctcp}VERSION{Ctcp}");
        await _upstreamConn.SendAsync($":bob!b@h PRIVMSG nova :{Ctcp}ACTION saluda{Ctcp}");
        await _upstreamConn.SendAsync(":bob!b@h PRIVMSG nova :despues");

        var seen = await a.ReadThroughAsync(l => l.EndsWith("despues", StringComparison.Ordinal), Timeout);
        Assert.Contains(seen, l => l.Contains($"{Ctcp}VERSION{Ctcp}", StringComparison.Ordinal));   // live: still answered
        await WaitUntilAsync(() => StoredMessages("bob").Count == 2);
        Assert.Equal([$"{Ctcp}ACTION saluda{Ctcp}", "despues"], StoredMessages("bob").Select(m => m.Parameters[^1]));
    }

    [Fact]
    public async Task DccOffer_IsRelayedLive_AndNeverReplayed()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time");
        string offer = $":bob!b@h PRIVMSG nova :{Ctcp}DCC SEND foto.png 3221225985 5000 1234{Ctcp}";
        await _upstreamConn.SendAsync(offer);
        await _upstreamConn.SendAsync(":bob!b@h PRIVMSG nova :despues");

        var seen = await a.ReadThroughAsync(l => l.EndsWith("despues", StringComparison.Ordinal), Timeout);
        Assert.Contains(seen, l => l.EndsWith($"PRIVMSG nova :{Ctcp}DCC SEND foto.png 3221225985 5000 1234{Ctcp}", StringComparison.Ordinal));
        await WaitUntilAsync(() => StoredMessages("bob").Count == 1);

        var b = await AttachAsync("phone", "server-time");
        var replay = await ReadThroughAckAsync(b);
        Assert.Contains(replay, m => m.Parameters[^1] == "despues");
        Assert.DoesNotContain(replay, m => m.Parameters[^1].Contains("DCC", StringComparison.Ordinal));
        Assert.Equal(["despues"], StoredMessages("bob").Select(m => m.Parameters[^1]));
    }

    [Fact]
    public async Task ClientDccOffer_GoesUpstreamAsIs_AndIsNotStored()
    {
        await StartAsync();
        var a = await AttachAsync("laptop", "server-time");
        string offer = $"PRIVMSG bob :{Ctcp}DCC SEND foto.png 3221225985 0 1234 77{Ctcp}";

        await a.SendAsync(offer, "PRIVMSG #lobby :despues");

        Assert.Equal(offer, await _upstreamConn.ReadLineAsync(Timeout));
        Assert.Equal(["#lobby", "despues"], Parse(await _upstreamConn.ReadLineAsync(Timeout)).Parameters);
        await WaitUntilAsync(() => StoredMessages("#lobby").Count == 1);
        Assert.Empty(StoredMessages("bob"));
    }

    [Fact]
    public async Task ClientCommands_RelayedUnchanged()
    {
        await StartAsync();
        var c = await AttachAsync("laptop", "");

        await c.SendAsync("AWAY :fuera", "MONITOR + bob", "WHOIS bob", "MODE #lobby +i", "LIST", "ISON bob alice", "MODE #lobby +b", "MONITOR - bob", "LIST *dev*");

        string[][] expected = [["AWAY", "fuera"], ["MONITOR", "+", "bob"], ["WHOIS", "bob"], ["MODE", "#lobby", "+i"], ["LIST"],
            ["ISON", "bob", "alice"], ["MODE", "#lobby", "+b"], ["MONITOR", "-", "bob"], ["LIST", "*dev*"]];
        foreach (var e in expected)
        {
            var m = Parse(await _upstreamConn.ReadLineAsync(Timeout));
            Assert.Equal(e[0], m.Command);
            Assert.Equal(e[1..], m.Parameters);
        }
    }

    [Fact]
    public async Task ListMonitorIsonAndListModeReplies_ReachTheClient()
    {
        await StartAsync();
        var c = await AttachAsync("laptop", "");
        await c.ExpectAsync(l => IsCommand(l, "366"), Timeout);
        string[] replies =
        [
            ":srv 321 nova Channel :Users  Name", ":srv 322 nova #lobby 3 :tema", ":srv 323 nova :End of /LIST",
            ":srv 303 nova :bob", ":srv 730 nova :bob!b@h", ":srv 731 nova :carol",
            ":srv 367 nova #lobby *!*@x alice 1764250000", ":srv 368 nova #lobby :End of Channel Ban List",
            ":srv 348 nova #lobby *!*@y alice 1764250000", ":srv 349 nova #lobby :End",
            ":srv 346 nova #lobby *!*@z alice 1764250000", ":srv 347 nova #lobby :End",
        ];
        foreach (var r in replies) await _upstreamConn.SendAsync(r);
        var seen = (await c.ReadThroughAsync(l => IsCommand(l, "347"), Timeout)).Select(l => Parse(l).Command).ToList();
        string[] codes = ["321", "322", "323", "303", "730", "731", "367", "368", "348", "349", "346", "347"];
        Assert.Equal(codes, seen.Where(codes.Contains).ToList());
    }
}
