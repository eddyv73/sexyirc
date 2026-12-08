using System.Collections.Concurrent;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class UpstreamSessionTests : IAsyncLifetime
{
    private const string Net = "testnet";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-upstream-" + Guid.NewGuid().ToString("N"));
    private readonly FakeIrcServer _server = new();
    private readonly FastTimeProvider _time = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<IrcMessage> _raised = new();
    private HistoryStore _history = null!;
    private BouncerState _state = null!;
    private UpstreamSession _session = null!;
    private Task _run = Task.CompletedTask;

    public Task InitializeAsync()
    {
        _history = new HistoryStore(Path.Combine(_dir, "history"));
        _state = BouncerState.Load(Path.Combine(_dir, "state.json"));
        var network = new BouncerNetwork
        {
            Name = Net,
            Host = "127.0.0.1",
            Port = _server.Port,
            Tls = false,
            Nick = "me",
            Channels = ["#lobby"],
        };
        _session = new UpstreamSession(network, _history, _state, _time);
        _session.LineReceived += _raised.Enqueue;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _cts.CancelAsync();
        await _run.WaitAsync(Timeout);
        await _session.DisposeAsync();
        await _server.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }


    [Fact]
    public async Task OwnEchoToServicesAmongTargets_IsNotRaisedNorStored()
    {
        var conn = await StartAndRegisterAsync("echo-message");
        _session.ExpectPrivateEcho("PRIVMSG", "NickServ,bob", "IDENTIFY hunter2");
        await conn.SendAsync(":me!u@h PRIVMSG NickServ,bob :IDENTIFY hunter2");
        await conn.SendAsync(":me!u@h PRIVMSG bob :IDENTIFY hunter2");
        await conn.SendAsync(":me!u@h PRIVMSG #lobby :después");
        await WaitRaisedAsync(m => IsText(m, "después"));
        Assert.DoesNotContain(_raised, m => m.GetParam(1) == "IDENTIFY hunter2");
    }

    private async Task<FakeIrcConnection> StartAndRegisterAsync(string caps = "")
    {
        _run = _session.StartAsync(_cts.Token);
        var conn = await _server.AcceptAsync(Timeout);
        await conn.RegisterAsync(caps);
        await conn.ExpectAsync(l => l == "JOIN #lobby", Timeout);
        return conn;
    }

    /// <summary>Waits until a raised line satisfies <paramref name="pred"/>.</summary>
    private async Task<IrcMessage> WaitRaisedAsync(Func<IrcMessage, bool> pred)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            var hit = _raised.FirstOrDefault(pred);
            if (hit is not null) return hit;
            await Task.Delay(10);
        }
        throw new TimeoutException("Expected line was not raised.");
    }

    private static bool IsText(IrcMessage m, string text) =>
        m.Command == "PRIVMSG" && m.GetParam(1) == text;

    [Fact]
    public async Task Registers_ThenJoinsConfiguredChannels()
    {
        _run = _session.StartAsync(_cts.Token);
        var conn = await _server.AcceptAsync(Timeout);

        Assert.Equal("me", await conn.RegisterAsync());
        Assert.Equal("JOIN #lobby", await conn.ExpectAsync(l => l.StartsWith("JOIN", StringComparison.Ordinal), Timeout));
        Assert.True(_session.IsRegistered);
        Assert.NotNull(_session.Client);
        Assert.Equal(Net, _session.NetworkName);
    }

    [Fact]
    public async Task RegistrationLines_AreNotRaised()
    {
        var conn = await StartAndRegisterAsync("server-time");
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :marker");
        await WaitRaisedAsync(m => IsText(m, "marker"));

        Assert.DoesNotContain(_raised, m => m.Command is "CAP" or "001");
    }

    [Fact]
    public async Task Privmsg_IsStoredInHistory_AndRaised()
    {
        var conn = await StartAndRegisterAsync();
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :hola");

        var raised = await WaitRaisedAsync(m => IsText(m, "hola"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", raised.Tags["time"]);

        var stored = Assert.Single(_history.ReadLast(Net, "#lobby", 10), m => m.Command == "PRIVMSG");
        Assert.Equal("hola", stored.GetParam(1));
        Assert.Equal("alice!a@h", stored.Prefix);
        Assert.Equal(raised.Tags["time"], stored.Tags["time"]);
    }

    [Fact]
    public async Task Privmsg_WithServerTime_KeepsIt()
    {
        var conn = await StartAndRegisterAsync("server-time");
        await conn.SendAsync("@time=2026-10-27T10:00:00.000Z :alice!a@h PRIVMSG #lobby :viejo");

        var raised = await WaitRaisedAsync(m => IsText(m, "viejo"));
        Assert.Equal("2026-10-27T10:00:00.000Z", raised.Tags["time"]);
    }

    [Fact]
    public async Task PrivateMessage_StoredUnderSenderNick()
    {
        var conn = await StartAndRegisterAsync();
        await conn.SendAsync(":bob!b@h PRIVMSG me :psst");
        await WaitRaisedAsync(m => IsText(m, "psst"));

        var stored = Assert.Single(_history.ReadLast(Net, "bob", 10));
        Assert.Equal("psst", stored.GetParam(1));
        Assert.DoesNotContain("me", _history.Targets(Net));
    }

    [Fact]
    public async Task OwnEchoedPrivateMessage_StoredUnderRecipient()
    {
        var conn = await StartAndRegisterAsync("echo-message");
        await conn.SendAsync(":me!u@h PRIVMSG bob :hi bob");
        await WaitRaisedAsync(m => IsText(m, "hi bob"));

        Assert.Equal("hi bob", Assert.Single(_history.ReadLast(Net, "bob", 10)).GetParam(1));
    }

    [Fact]
    public async Task QuitAndNick_StoredInEachSharedChannel()
    {
        var conn = await StartAndRegisterAsync();
        await conn.SendAsync(":me!u@h JOIN #lobby");
        await conn.SendAsync(":me!u@h JOIN #other");
        await conn.SendAsync(":me!u@h JOIN #lonely");
        await conn.SendAsync(":alice!a@h JOIN #lobby");
        await conn.SendAsync(":alice!a@h JOIN #other");
        await conn.SendAsync(":alice!a@h NICK alicia");
        await conn.SendAsync(":alicia!a@h QUIT :bye");
        await WaitRaisedAsync(m => m.Command == "QUIT");

        foreach (string ch in new[] { "#lobby", "#other" })
        {
            var cmds = _history.ReadLast(Net, ch, 10).Select(m => m.Command).ToArray();
            Assert.Contains("NICK", cmds);
            Assert.Contains("QUIT", cmds);
        }
        var lonely = _history.ReadLast(Net, "#lonely", 10).Select(m => m.Command).ToArray();
        Assert.DoesNotContain("NICK", lonely);
        Assert.DoesNotContain("QUIT", lonely);
    }

    [Fact]
    public async Task OwnJoinAndPart_RecordedInState()
    {
        var conn = await StartAndRegisterAsync();
        await conn.SendAsync(":me!u@h JOIN #extra");
        await conn.SendAsync(":me!u@h PART #lobby :later");
        await WaitRaisedAsync(m => m.Command == "PART");

        Assert.Equal(["#extra"], _state.EffectiveChannels(Net, ["#lobby"]));
        Assert.Equal(["#extra"], BouncerState.Load(Path.Combine(_dir, "state.json")).EffectiveChannels(Net, ["#lobby"]));
    }

    [Fact]
    public async Task SendFromClient_ForwardsLine()
    {
        var conn = await StartAndRegisterAsync();
        _session.SendFromClient("PRIVMSG #lobby :desde cliente");

        Assert.Equal("PRIVMSG #lobby :desde cliente", await conn.ExpectAsync(l => l.StartsWith("PRIVMSG", StringComparison.Ordinal), Timeout));
        Assert.DoesNotContain(_history.ReadLast(Net, "#lobby", 10), m => m.Command == "PRIVMSG");
    }

    [Fact]
    public async Task ServerDrop_ReconnectsAndRejoins()
    {
        var conn = await StartAndRegisterAsync();
        conn.Drop();

        var conn2 = await _server.AcceptAsync(Timeout);
        await conn2.RegisterAsync();
        Assert.Equal("JOIN #lobby", await conn2.ExpectAsync(l => l.StartsWith("JOIN", StringComparison.Ordinal), Timeout));
        // Attempts reset after the first registration, so the wait before reconnecting was the first step.
        Assert.Contains(TimeSpan.FromSeconds(1), _time.Delays);
        Assert.DoesNotContain(TimeSpan.FromSeconds(2), _time.Delays);
    }

    [Fact]
    public async Task SilentServer_IsPingedThenDroppedAndReconnected()
    {
        var conn = await StartAndRegisterAsync();

        _time.Advance(TimeSpan.FromSeconds(121));
        Assert.Equal("PING :sexyirc-bouncer", await conn.ExpectAsync(l => l.StartsWith("PING", StringComparison.Ordinal), Timeout));
        Assert.True(_session.IsRegistered); // still waiting for a reply

        _time.Advance(TimeSpan.FromSeconds(61));
        var conn2 = await _server.AcceptAsync(Timeout);
        await conn2.RegisterAsync();
        Assert.Equal("JOIN #lobby", await conn2.ExpectAsync(l => l.StartsWith("JOIN", StringComparison.Ordinal), Timeout));
    }

    [Fact]
    public async Task ServerAnsweringKeepalive_StaysConnected()
    {
        var conn = await StartAndRegisterAsync();

        _time.Advance(TimeSpan.FromSeconds(121));
        await conn.ExpectAsync(l => l == "PING :sexyirc-bouncer", Timeout);
        await conn.SendAsync($":{FakeIrcConnection.ServerName} PONG {FakeIrcConnection.ServerName} :sexyirc-bouncer");
        await WaitRaisedAsync(m => m.Command == "PONG");

        _time.Advance(TimeSpan.FromSeconds(61));
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :still here");
        await WaitRaisedAsync(m => IsText(m, "still here"));
        Assert.True(_session.IsRegistered);
        await Assert.ThrowsAsync<TimeoutException>(() => _server.AcceptAsync(TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task ThrowingSubscriber_DoesNotAffectOthersOrConnection()
    {
        var others = new ConcurrentQueue<IrcMessage>();
        _session.LineReceived += _ => throw new InvalidOperationException("downstream bug");
        _session.LineReceived += others.Enqueue;
        var conn = await StartAndRegisterAsync();

        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :uno");
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :dos");
        await WaitRaisedAsync(m => IsText(m, "dos"));

        Assert.Equal(["uno", "dos"], others.Where(m => m.Command == "PRIVMSG").Select(m => m.GetParam(1)));
        Assert.True(_session.IsRegistered);
        // IrcClient still applied the lines after the throwing handler (membership tracking keeps working).
        await conn.SendAsync(":me!u@h JOIN #x");
        await WaitRaisedAsync(m => m.Command == "JOIN");
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :tres");
        await WaitRaisedAsync(m => IsText(m, "tres"));
        Assert.NotNull(_session.Client!.GetChannel("#x"));
    }

    [Fact]
    public async Task FailedConnects_BackOffExponentially()
    {
        int port = _server.Port;
        await _server.DisposeAsync(); // nobody listening: every attempt fails
        var network = new BouncerNetwork { Name = Net, Host = "127.0.0.1", Port = port, Tls = false, Nick = "me" };
        await using var session = new UpstreamSession(network, _history, _state, _time);
        _run = session.StartAsync(_cts.Token);

        var deadline = DateTime.UtcNow + Timeout;
        while (_time.Delays.Count < 3 && DateTime.UtcNow < deadline) await Task.Delay(10);

        Assert.Equal([1, 2, 4], _time.Delays.Take(3).Select(d => d.TotalSeconds));
    }

    [Fact]
    public async Task ReplayedHistoryOnRejoin_IsNotDuplicated()
    {
        var conn = await StartAndRegisterAsync("server-time message-tags");
        const string line = "@time=2026-10-27T10:00:00.000Z;msgid=abc123 :alice!a@h PRIVMSG #lobby :una vez";
        await conn.SendAsync(line);
        await conn.SendAsync(line);
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :marker");
        await WaitRaisedAsync(m => IsText(m, "marker"));

        Assert.Single(_history.ReadLast(Net, "#lobby", 10), m => IsText(m, "una vez"));
        Assert.Single(_raised, m => IsText(m, "una vez"));
    }

    [Fact]
    public async Task StartAsync_CompletesOnCancellation()
    {
        await StartAndRegisterAsync();
        await _cts.CancelAsync();
        await _run.WaitAsync(Timeout);
        Assert.Null(_session.Client);
        Assert.False(_session.IsRegistered);
    }

    [Fact]
    public async Task Cycle_InSameMillisecond_RaisesJoin_AndKeepsChannel()
    {
        var conn = await StartAndRegisterAsync("server-time");
        await conn.SendAsync("@time=2026-10-27T10:00:00.000Z :me!u@h PART #lobby");
        await conn.SendAsync("@time=2026-10-27T10:00:00.000Z :me!u@h JOIN #lobby");
        await WaitRaisedAsync(m => m.Command == "JOIN" && m.GetParam(0) == "#lobby");

        Assert.Equal(["PART", "JOIN"], _history.ReadLast(Net, "#lobby", 10).Select(m => m.Command));
        Assert.Equal(["#lobby"], _state.EffectiveChannels(Net, ["#lobby"]));
        Assert.Equal(["#lobby"], BouncerState.Load(Path.Combine(_dir, "state.json")).EffectiveChannels(Net, ["#lobby"]));
    }

    [Fact]
    public async Task MultiTargetKick_EachKickStoredAndRaised()
    {
        var conn = await StartAndRegisterAsync("server-time");
        await conn.SendAsync("@time=2026-10-27T10:00:00.000Z :op!o@h KICK #lobby a :fuera");
        await conn.SendAsync("@time=2026-10-27T10:00:00.000Z :op!o@h KICK #lobby b :fuera");
        await WaitRaisedAsync(m => m.Command == "KICK" && m.GetParam(1) == "b");

        Assert.Equal(["a", "b"], _raised.Where(m => m.Command == "KICK").Select(m => m.GetParam(1)));
        Assert.Equal(2, _history.ReadLast(Net, "#lobby", 10).Count(m => m.Command == "KICK"));
    }

    [Fact]
    public async Task IdenticalLines_WithoutServerTime_InSameMillisecond_BothStoredAndRaised()
    {
        var conn = await StartAndRegisterAsync();
        _time.Freeze();
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :otra vez");
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :otra vez");
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :marker");
        await WaitRaisedAsync(m => IsText(m, "marker"));

        Assert.Equal(2, _raised.Count(m => IsText(m, "otra vez")));
        Assert.Equal(2, _history.ReadLast(Net, "#lobby", 10).Count(m => IsText(m, "otra vez")));
    }

    [Fact]
    public async Task ResentLineWithServerTime_IsNotDuplicated()
    {
        var conn = await StartAndRegisterAsync("server-time");
        const string line = "@time=2026-10-27T10:00:00.000Z :alice!a@h PRIVMSG #lobby :repetida";
        await conn.SendAsync(line);
        await conn.SendAsync(line);
        await conn.SendAsync(":alice!a@h PRIVMSG #lobby :marker");
        await WaitRaisedAsync(m => IsText(m, "marker"));

        Assert.Single(_history.ReadLast(Net, "#lobby", 10), m => IsText(m, "repetida"));
        Assert.Single(_raised, m => IsText(m, "repetida"));
    }

    [Fact]
    public async Task NetworkWithNullChannels_StillConnects()
    {
        var network = new BouncerNetwork { Name = Net, Host = "127.0.0.1", Port = _server.Port, Tls = false, Nick = "me", Channels = null! };
        await using var session = new UpstreamSession(network, _history, _state, _time);
        _run = session.StartAsync(_cts.Token);

        var conn = await _server.AcceptAsync(Timeout);
        Assert.Equal("me", await conn.RegisterAsync());
    }

    [Fact]
    public void NextBackoff_DoublesAndCapsAt300s()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), _session.NextBackoff(0));
        Assert.Equal(TimeSpan.FromSeconds(2), _session.NextBackoff(1));
        Assert.Equal(TimeSpan.FromSeconds(4), _session.NextBackoff(2));
        Assert.Equal(TimeSpan.FromSeconds(256), _session.NextBackoff(8));
        Assert.Equal(TimeSpan.FromSeconds(300), _session.NextBackoff(9));
        Assert.Equal(TimeSpan.FromSeconds(300), _session.NextBackoff(1000));
        Assert.Equal(TimeSpan.FromSeconds(300), _session.NextBackoff(int.MaxValue));
    }

    /// <summary>
    /// Records every requested timer delay but fires it after a few milliseconds; its clock is the real
    /// clock plus an offset the test can <see cref="Advance"/>.
    /// </summary>
    private sealed class FastTimeProvider : TimeProvider
    {
        private readonly ConcurrentQueue<TimeSpan> _delays = new();
        private long _offsetTicks;
        private long _frozenTicks; // 0: not frozen
        public IReadOnlyCollection<TimeSpan> Delays => _delays;

        public void Advance(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

        /// <summary>Stops the clock at the current instant (every later <see cref="GetUtcNow"/> returns it).</summary>
        public void Freeze() => Interlocked.Exchange(ref _frozenTicks, GetUtcNow().UtcTicks);

        public override DateTimeOffset GetUtcNow() =>
            Interlocked.Read(ref _frozenTicks) is var f and not 0
                ? new DateTimeOffset(f, TimeSpan.Zero)
                : base.GetUtcNow().AddTicks(Interlocked.Read(ref _offsetTicks));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != global::System.Threading.Timeout.InfiniteTimeSpan)
            {
                _delays.Enqueue(dueTime);
                dueTime = TimeSpan.FromMilliseconds(5);
            }
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
