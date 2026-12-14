using System.Net;
using System.Net.Sockets;
using System.Text;
using SexyIRC.Bouncer.Downstream;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class DownstreamAuthTests : IAsyncLifetime
{
    private const string Net = "homelab";
    private const string Password = "secret";
    private const int ExtraUsers = 120; // enough to need several 353 chunks
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-downstream-" + Guid.NewGuid().ToString("N"));
    private readonly FakeIrcServer _server = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<TlsTestClient> _clients = [];
    private HistoryStore _history = null!;
    private BouncerState _state = null!;
    private UpstreamSession _upstream = null!;
    private FakeIrcConnection _upstreamConn = null!;
    private DownstreamListener _listener = null!;
    private Task _upstreamRun = Task.CompletedTask;
    private Task _listenerRun = Task.CompletedTask;

    public async Task InitializeAsync()
    {
        _history = new HistoryStore(Path.Combine(_dir, "history"));
        _state = BouncerState.Load(Path.Combine(_dir, "state.json"));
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
        };

        _upstream = new UpstreamSession(network, _history, _state);
        _upstreamRun = _upstream.StartAsync(_cts.Token);
        _upstreamConn = await _server.AcceptAsync(Timeout);
        await _upstreamConn.RegisterAsync();
        await _upstreamConn.ExpectAsync(l => l == "JOIN #lobby", Timeout);
        // The server renames us (as after a nick collision) and confirms the join with topic and names.
        string extra = string.Join(' ', Enumerable.Range(1, ExtraUsers).Select(i => $"user{i:D3}"));
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 005 nova CHANTYPES=# NETWORK=Homelab :are supported by this server");
        await _upstreamConn.SendAsync(":nova!u@h NICK nova_");
        await _upstreamConn.SendAsync(":nova_!u@h JOIN #lobby");
        await _upstreamConn.ExpectAsync(l => l == "MODE #lobby", Timeout);
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 332 nova_ #lobby :Bienvenidos a lobby");
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 353 nova_ = #lobby :nova_ @alice +bob {extra}");
        await _upstreamConn.SendAsync($":{FakeIrcConnection.ServerName} 366 nova_ #lobby :End of /NAMES list.");
        await WaitUntilAsync(() =>
            _upstream.Client is { Nick: "nova_" } c
            && c.GetChannel("#lobby") is { Topic: not null, UserCount: 3 + ExtraUsers });

        _listener = new DownstreamListener(config, BouncerCertificate.LoadOrCreate(_dir),
            new Dictionary<string, UpstreamSession> { [Net] = _upstream }, _history, _state);
        _listenerRun = _listener.StartAsync(_cts.Token);
    }

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        await _cts.CancelAsync();
        await _listenerRun.WaitAsync(Timeout);
        await _listener.DisposeAsync();
        await _upstreamRun.WaitAsync(Timeout);
        await _upstream.DisposeAsync();
        await _server.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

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

    private async Task<TlsTestClient> ConnectAsync()
    {
        var client = await TlsTestClient.ConnectAsync(_listener.Port);
        _clients.Add(client);
        return client;
    }

    private static bool IsNumeric(string line, string numeric) =>
        line.Split(' ') is [_, var cmd, ..] && cmd == numeric;

    private static string Plain(string authzid, string authcid, string password) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{authzid}\0{authcid}\0{password}"));

    /// <summary>The upstream must never see anything on behalf of a client that failed to authenticate.</summary>
    private async Task AssertUpstreamUntouchedAsync() =>
        await Assert.ThrowsAsync<TimeoutException>(() => _upstreamConn.ReadLineAsync(TimeSpan.FromMilliseconds(300)));

    [Fact]
    public async Task WrongPassword_GetsErrorAndClose()
    {
        var client = await ConnectAsync();
        await client.SendAsync("PASS wrong", "NICK nova", "USER nova/homelab@laptop 0 * :Nova");

        var lines = await client.ReadUntilClosedAsync(Timeout);

        Assert.Equal(["ERROR :Invalid credentials"], lines);
        await AssertUpstreamUntouchedAsync();
        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task WrongUser_GetsErrorAndClose()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER mallory/homelab 0 * :M");

        Assert.Equal(["ERROR :Invalid credentials"], await client.ReadUntilClosedAsync(Timeout));
    }

    [Fact]
    public async Task UnknownNetwork_GetsErrorAndClose()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/nope@laptop 0 * :Nova");

        var lines = await client.ReadUntilClosedAsync(Timeout);

        Assert.Equal(["ERROR :Unknown network nope"], lines);
        await AssertUpstreamUntouchedAsync();
    }

    [Fact]
    public async Task UnknownNetwork_WithWrongPassword_DoesNotRevealNetworks()
    {
        var client = await ConnectAsync();
        await client.SendAsync("PASS wrong", "NICK nova", "USER nova/nope 0 * :Nova");

        Assert.Equal(["ERROR :Invalid credentials"], await client.ReadUntilClosedAsync(Timeout));
    }

    [Fact]
    public async Task SaslPlain_Success_Receives001AndJoinForChannels()
    {
        var client = await ConnectAsync();
        await client.SendAsync("CAP LS 302", "NICK whatever", "USER whatever 0 * :Nova");

        string ls = await client.ExpectAsync(l => l.Contains(" CAP * LS "), Timeout);
        var offered = ls[(ls.LastIndexOf(':') + 1)..].Split(' ').Select(c => c.Split('=')[0]);
        Assert.Equal(["batch", "echo-message", "message-tags", "sasl", "server-time"], offered.Order());

        await client.SendAsync("CAP REQ :sasl server-time");
        Assert.EndsWith("CAP * ACK :sasl server-time", await client.ExpectAsync(l => l.Contains(" CAP "), Timeout));

        await client.SendAsync("AUTHENTICATE PLAIN");
        Assert.Equal("AUTHENTICATE +", await client.ReadLineAsync(Timeout));
        await client.SendAsync($"AUTHENTICATE {Plain("", "nova/homelab@laptop", Password)}");
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "900"));
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "903"));

        await client.SendAsync("CAP END");
        var lines = await client.ReadThroughAsync(l => IsNumeric(l, "366"), Timeout);

        Assert.StartsWith($":{FakeIrcConnection.ServerName} 001 nova_ ", lines[0]);
        Assert.Contains(":nova_!kuser@bouncer JOIN #lobby", lines);
        Assert.Contains($":{FakeIrcConnection.ServerName} 332 nova_ #lobby :Bienvenidos a lobby", lines);
        var names = lines.Where(l => IsNumeric(l, "353")).ToList();
        Assert.All(names, l => Assert.StartsWith($":{FakeIrcConnection.ServerName} 353 nova_ = #lobby :", l));
        Assert.EndsWith(" 366 nova_ #lobby :End of /NAMES list.", lines[^1]);
        Assert.Contains(names, l => l.Split(' ').Contains("@alice") || l.EndsWith(":@alice", StringComparison.Ordinal));

        var session = Assert.Single(_listener.Sessions);
        Assert.Equal(new UserIdentity("nova", Net, "laptop"), session.Identity);
        Assert.True(session.IsRegistered);
    }

    [Fact]
    public async Task SaslPlain_WrongPassword_Gets904ThenErrorAndClose_NoRetry()
    {
        var client = await ConnectAsync();
        await client.SendAsync("CAP LS 302", "CAP REQ :sasl", "AUTHENTICATE PLAIN");
        await client.ExpectAsync(l => l == "AUTHENTICATE +", Timeout);
        await client.SendAsync($"AUTHENTICATE {Plain("", "nova/homelab", "nope")}");
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "904"));

        // A second guess on the same connection must not be offered (no new "AUTHENTICATE +").
        try { await client.SendAsync("AUTHENTICATE PLAIN"); }
        catch (IOException) { } // already closed by the bouncer
        Assert.Equal(["ERROR :Invalid credentials"], await client.ReadUntilClosedAsync(Timeout));
        await AssertUpstreamUntouchedAsync();
        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task SaslPlain_UnknownNetwork_Gets904ThenErrorAndClose()
    {
        var client = await ConnectAsync();
        await client.SendAsync("CAP LS 302", "CAP REQ :sasl", "AUTHENTICATE PLAIN");
        await client.ExpectAsync(l => l == "AUTHENTICATE +", Timeout);
        await client.SendAsync($"AUTHENTICATE {Plain("", "nova/nope", Password)}");
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "904"));

        Assert.Equal(["ERROR :Unknown network nope"], await client.ReadUntilClosedAsync(Timeout));
    }

    [Fact]
    public async Task Registration_UsesUpstreamCurrentNick()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");

        var lines = await client.ReadThroughAsync(l => IsNumeric(l, "366"), Timeout);

        Assert.StartsWith($":{FakeIrcConnection.ServerName} 001 nova_ :", lines[0]);
        Assert.Equal(["001", "002", "003", "004", "005", "375", "376"], lines.Take(7).Select(l => l.Split(' ')[1]));
        Assert.Contains($":{FakeIrcConnection.ServerName} 005 nova_ CHANTYPES=# NETWORK=Homelab :are supported by this server", lines);
        Assert.Equal(new UserIdentity("nova", Net, "default"), Assert.Single(_listener.Sessions).Identity);
    }

    [Fact]
    public async Task PassWithUserPrefix_ZncStyle_Works()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS nova/homelab@phone:{Password}", "NICK k", "USER k 0 * :Nova");

        string welcome = await client.ReadLineAsync(Timeout);

        Assert.StartsWith($":{FakeIrcConnection.ServerName} 001 nova_ ", welcome);
        Assert.Equal(new UserIdentity("nova", Net, "phone"), Assert.Single(_listener.Sessions).Identity);
    }

    [Fact]
    public async Task Names_AreSplitIntoChunksOfAtMost400Bytes()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");

        var names = (await client.ReadThroughAsync(l => IsNumeric(l, "366"), Timeout))
            .Where(l => IsNumeric(l, "353")).ToList();

        Assert.True(names.Count > 1);
        Assert.All(names, l => Assert.True(Encoding.UTF8.GetByteCount(l) <= 400, $"{l.Length}: {l}"));
        var nicks = names.SelectMany(l => l[(l.IndexOf(" :", StringComparison.Ordinal) + 2)..].Split(' ')).ToList();
        Assert.Equal(3 + ExtraUsers, nicks.Count);
        Assert.Contains("@alice", nicks);
        Assert.Contains("+bob", nicks);
        Assert.Contains($"user{ExtraUsers:D3}", nicks);
    }

    [Fact]
    public async Task CapNegotiation_HoldsRegistrationUntilCapEnd()
    {
        var client = await ConnectAsync();
        await client.SendAsync("CAP LS", $"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");
        await client.ExpectAsync(l => l.Contains(" CAP * LS "), Timeout);
        await Assert.ThrowsAsync<TimeoutException>(() => client.ReadLineAsync(TimeSpan.FromMilliseconds(300)));

        await client.SendAsync("CAP END");
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "001"));
    }

    [Fact]
    public async Task MalformedLines_AreSkipped()
    {
        var client = await ConnectAsync();
        await client.SendAsync("", "@", ":onlyprefix", "   ", $"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");

        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "001"));
    }

    [Fact]
    public async Task OverlongLine_IsSkipped()
    {
        var client = await ConnectAsync();
        await client.SendAsync("PRIVMSG x :" + new string('A', 20_000), $"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");

        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "001")); // no 451: the line never reached the parser
    }

    [Fact]
    public async Task ClientDisconnect_RemovesSession()
    {
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");
        await client.ExpectAsync(l => IsNumeric(l, "366"), Timeout);
        Assert.Single(_listener.Sessions);

        client.Drop();

        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task FailedTlsHandshake_DoesNotAffectListener()
    {
        using (var plain = new TcpClient())
        {
            await plain.ConnectAsync(IPAddress.Loopback, _listener.Port);
            await plain.GetStream().WriteAsync("NICK nova\r\nUSER nova/homelab 0 * :x\r\n"u8.ToArray());
            await plain.GetStream().FlushAsync();
        }

        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");
        Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "001"));
    }

    [Fact]
    public async Task Ping_BeforeRegistration_IsAnsweredLocally()
    {
        var client = await ConnectAsync();
        await client.SendAsync("PING :abc");

        Assert.EndsWith("PONG sexyirc-bouncer :abc", await client.ReadLineAsync(Timeout));
        await AssertUpstreamUntouchedAsync();
    }

    // ---- pre-authentication limits ---------------------------------------

    /// <summary>True once the peer closed (or reset) <paramref name="tcp"/>; false if it is still open after <paramref name="wait"/>.</summary>
    private static async Task<bool> ClosedWithinAsync(TcpClient tcp, TimeSpan wait)
    {
        using var cts = new CancellationTokenSource(wait);
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                int n = await tcp.GetStream().ReadAsync(buffer, cts.Token);
                if (n == 0) return true;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return false; }
        catch (Exception e) when (e is IOException or SocketException) { return true; }
    }

    private async Task<TcpClient> ConnectRawAsync()
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _listener.Port);
        return tcp;
    }

    [Fact]
    public async Task RawTcp_NeverHandshaking_IsClosedAtRegistrationDeadline()
    {
        _listener.RegistrationTimeout = TimeSpan.FromMilliseconds(500);
        using var tcp = await ConnectRawAsync();

        var started = DateTime.UtcNow;
        Assert.True(await ClosedWithinAsync(tcp, TimeSpan.FromSeconds(5)), "silent TCP connection was never closed");
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(300));
        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task TlsClient_NeverRegistering_GetsErrorAndIsClosedAtDeadline()
    {
        _listener.RegistrationTimeout = TimeSpan.FromMilliseconds(500);
        var client = await ConnectAsync();
        await client.SendAsync("NICK nova"); // never sends USER

        var lines = await client.ReadUntilClosedAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(lines, l => l.StartsWith("ERROR ", StringComparison.Ordinal));
        await AssertUpstreamUntouchedAsync();
        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task RegistrationDeadline_FollowsTheListenerClock()
    {
        var clock = new ManualTimeProvider();
        _listener.RegistrationTimeout = TimeSpan.FromMilliseconds(500);
        _listener.Time = clock;
        var client = await ConnectAsync();
        await client.SendAsync("NICK nova"); // never sends USER
        await WaitUntilAsync(() => _listener.Sessions.Count == 1);

        clock.Advance(TimeSpan.FromSeconds(1));
        var lines = await client.ReadUntilClosedAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("ERROR :Registration timed out", lines);
        await WaitUntilAsync(() => _listener.Sessions.Count == 0);
    }

    [Fact]
    public async Task RegisteredClient_IsNotClosedByRegistrationDeadline()
    {
        // A manual clock: registering takes no deadline time however loaded the machine is, and the deadline
        // passes exactly when the test says so.
        var clock = new ManualTimeProvider();
        _listener.RegistrationTimeout = TimeSpan.FromMilliseconds(500);
        _listener.Time = clock;
        var client = await ConnectAsync();
        await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");
        await client.ExpectAsync(l => IsNumeric(l, "366"), Timeout);

        clock.Advance(TimeSpan.FromSeconds(1));         // the registration deadline fires now
        await client.SendAsync("PING :sigo");
        await client.ExpectAsync(l => l.EndsWith(":sigo", StringComparison.Ordinal), Timeout);
        Assert.Single(_listener.Sessions);
    }

    [Fact]
    public async Task UnregisteredConnections_AreCapped_33rdIsRejected()
    {
        var pending = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 32; i++) pending.Add(await ConnectRawAsync());
            await WaitUntilAsync(() => _listener.Sessions.Count == 32);

            using var extra = await ConnectRawAsync();
            Assert.True(await ClosedWithinAsync(extra, TimeSpan.FromSeconds(3)), "33rd pending connection was accepted");
            Assert.Equal(32, _listener.Sessions.Count);
            Assert.False(await ClosedWithinAsync(pending[0], TimeSpan.FromMilliseconds(200)));

            // Once pending connections go away, new clients are served again.
            foreach (var p in pending) p.Dispose();
            pending.Clear();
            await WaitUntilAsync(() => _listener.Sessions.Count == 0);
            var client = await ConnectAsync();
            await client.SendAsync($"PASS {Password}", "NICK nova", "USER nova/homelab 0 * :Nova");
            Assert.True(IsNumeric(await client.ReadLineAsync(Timeout), "001"));
        }
        finally
        {
            foreach (var p in pending) p.Dispose();
        }
    }
}
