using SexyIRC.Bouncer;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>Hot reload of the bouncer config (SIGHUP): only the networks that changed are touched.</summary>
public class BouncerReloadTests : IAsyncLifetime
{
    private const string Password = "pw";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-reload-" + Guid.NewGuid().ToString("N"));
    private readonly FakeIrcServer _alphaServer = new();
    private readonly FakeIrcServer _betaServer = new();
    private readonly List<TlsTestClient> _clients = [];
    private readonly StringWriter _log = new();
    private BouncerHost? _host;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        await _alphaServer.DisposeAsync();
        await _betaServer.DisposeAsync();
        if (_host is not null) await _host.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private BouncerNetwork Alpha() => new()
    {
        Name = "alpha", Host = "127.0.0.1", Port = _alphaServer.Port, Tls = false, Nick = "nova", Channels = ["#lobby"],
    };

    private BouncerNetwork Beta() => new()
    {
        Name = "beta", Host = "127.0.0.1", Port = _betaServer.Port, Tls = false, Nick = "nova", Channels = ["#side"],
    };

    private static BouncerConfig Config(params BouncerNetwork[] networks) => new()
    {
        Listen = new ListenConfig { Address = "127.0.0.1", Port = 0 },
        User = "nova",
        PasswordHash = PasswordHasher.Hash(Password),
        Networks = [.. networks],
    };

    private async Task<BouncerHost> StartHostAsync(BouncerConfig config) =>
        _host = await BouncerHost.StartAsync(config, _dir, _log, CancellationToken.None);

    /// <summary>Accepts the bouncer's connection to <paramref name="server"/> and registers it.</summary>
    private static async Task<FakeIrcConnection> AcceptRegisteredAsync(FakeIrcServer server)
    {
        var conn = await server.AcceptAsync(Timeout);
        await conn.RegisterAsync();
        return conn;
    }

    private async Task<TlsTestClient> AttachAsync(string network, string password = Password)
    {
        var c = await TlsTestClient.ConnectAsync(_host!.Port);
        _clients.Add(c);
        await c.SendAsync($"PASS {password}", "NICK nova", $"USER nova/{network}@test 0 * :Nova");
        return c;
    }

    private async Task<TlsTestClient> AttachRegisteredAsync(string network)
    {
        var c = await AttachAsync(network);
        await c.ExpectAsync(l => IrcMessageParser.Parse(l).Command is "376" or "422", Timeout);
        return c;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(20);
        }
    }

    /// <summary>Lines the bouncer sends to <paramref name="conn"/> up to (and including) the first matching one.</summary>
    private static async Task<List<string>> ReadThroughAsync(FakeIrcConnection conn, Func<string, bool> pred)
    {
        var lines = new List<string>();
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            string line = await conn.ReadLineAsync(deadline - DateTime.UtcNow);
            lines.Add(line);
            if (pred(line)) return lines;
        }
    }

    [Fact]
    public async Task Reload_AfterDispose_ThrowsInsteadOfHanging()
    {
        var host = await StartHostAsync(Config(Alpha()));
        await AcceptRegisteredAsync(_alphaServer);
        await host.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            host.ReloadAsync(Config(Alpha()), CancellationToken.None).WaitAsync(Timeout));
    }

    [Fact]
    public async Task Reload_UnchangedNetwork_KeepsSameUpstreamSessionAndClients()
    {
        var host = await StartHostAsync(Config(Alpha(), Beta()));
        var alpha = await AcceptRegisteredAsync(_alphaServer);
        await AcceptRegisteredAsync(_betaServer);
        var alphaSession = host.Upstreams["alpha"];
        await WaitUntilAsync(() => alphaSession.IsRegistered);
        var client = await AttachRegisteredAsync("alpha");

        var sameAlpha = Alpha();
        sameAlpha.Channels = ["#LOBBY"]; // channel names compare case-insensitively
        var changedBeta = Beta();
        changedBeta.Channels = ["#side", "#more"];
        var result = await host.ReloadAsync(Config(sameAlpha, changedBeta), CancellationToken.None);

        Assert.Equal(["alpha"], result.Unchanged);
        Assert.Equal(["beta"], result.Restarted);
        Assert.Empty(result.Added);
        Assert.Empty(result.Removed);
        Assert.Same(alphaSession, host.Upstreams["alpha"]);

        // The client still relays both ways, and the network never got a QUIT.
        await alpha.SendAsync(":bob!b@h PRIVMSG #lobby :still here");
        await client.ExpectAsync(l => l.Contains("still here", StringComparison.Ordinal), Timeout);
        await client.SendAsync("PRIVMSG #lobby :me too");
        var sent = await ReadThroughAsync(alpha, l => l == "PRIVMSG #lobby :me too");
        Assert.DoesNotContain(sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reload_AddedNetwork_ConnectsIt()
    {
        var host = await StartHostAsync(Config(Alpha()));
        await AcceptRegisteredAsync(_alphaServer);
        var alphaSession = host.Upstreams["alpha"];

        var result = await host.ReloadAsync(Config(Alpha(), Beta()), CancellationToken.None);

        Assert.Equal(["beta"], result.Added);
        Assert.Equal(["alpha"], result.Unchanged);
        Assert.Same(alphaSession, host.Upstreams["alpha"]);
        var beta = await AcceptRegisteredAsync(_betaServer);
        await beta.ExpectAsync(l => l == "JOIN #side", Timeout);

        // Clients can attach to the new network.
        var client = await AttachRegisteredAsync("beta");
        await beta.SendAsync(":bob!b@h PRIVMSG #side :hola beta");
        await client.ExpectAsync(l => l.Contains("hola beta", StringComparison.Ordinal), Timeout);
    }

    [Fact]
    public async Task Reload_RemovedNetwork_SendsQuitAndClosesItsClients()
    {
        var host = await StartHostAsync(Config(Alpha(), Beta()));
        var alpha = await AcceptRegisteredAsync(_alphaServer);
        var beta = await AcceptRegisteredAsync(_betaServer);
        await WaitUntilAsync(() => host.Upstreams["beta"].IsRegistered);
        var alphaClient = await AttachRegisteredAsync("alpha");
        var betaClient = await AttachRegisteredAsync("beta");

        var reload = host.ReloadAsync(Config(Alpha()), CancellationToken.None);
        await beta.ExpectAsync(l => l == "QUIT :sexyirc-bouncer: network removed", Timeout);
        beta.Drop();
        var result = await reload.WaitAsync(Timeout);

        Assert.Equal(["beta"], result.Removed);
        Assert.Equal(["alpha"], result.Unchanged);
        Assert.False(host.Upstreams.ContainsKey("beta"));
        var closing = await betaClient.ReadUntilClosedAsync(Timeout);
        Assert.Contains("ERROR :Network removed", closing);

        // The removed network is gone for new clients; the other one keeps working.
        var late = await AttachAsync("beta");
        Assert.Contains("ERROR :Unknown network beta", await late.ReadUntilClosedAsync(Timeout));
        await alpha.SendAsync(":bob!b@h PRIVMSG #lobby :alpha lives");
        await alphaClient.ExpectAsync(l => l.Contains("alpha lives", StringComparison.Ordinal), Timeout);
    }

    [Fact]
    public async Task Reload_ChangedNetwork_Restarts()
    {
        var host = await StartHostAsync(Config(Alpha()));
        var alpha = await AcceptRegisteredAsync(_alphaServer);
        var oldSession = host.Upstreams["alpha"];
        await WaitUntilAsync(() => oldSession.IsRegistered);
        var client = await AttachRegisteredAsync("alpha");

        var changed = Alpha();
        changed.Nick = "nova2";
        var reload = host.ReloadAsync(Config(changed), CancellationToken.None);
        await alpha.ExpectAsync(l => l.StartsWith("QUIT", StringComparison.Ordinal), Timeout);
        alpha.Drop();
        var result = await reload.WaitAsync(Timeout);

        Assert.Equal(["alpha"], result.Restarted);
        Assert.NotSame(oldSession, host.Upstreams["alpha"]);
        Assert.Same(host.History, _host!.History); // one history store and state per process
        var again = await _alphaServer.AcceptAsync(Timeout);
        Assert.Equal("nova2", await again.RegisterAsync());

        // Clients of the restarted network are closed so they reconnect (and get the replay).
        Assert.Contains("ERROR :Network restarting", await client.ReadUntilClosedAsync(Timeout));
        var back = await AttachRegisteredAsync("alpha");
        await again.SendAsync(":bob!b@h PRIVMSG #lobby :after restart");
        await back.ExpectAsync(l => l.Contains("after restart", StringComparison.Ordinal), Timeout);
    }

    [Fact]
    public async Task Reload_NewPassword_AppliesToNewConnections()
    {
        var host = await StartHostAsync(Config(Alpha()));
        await AcceptRegisteredAsync(_alphaServer);

        var next = Config(Alpha());
        next.PasswordHash = PasswordHasher.Hash("new-pw");
        await host.ReloadAsync(next, CancellationToken.None);

        var old = await AttachAsync("alpha");
        Assert.Contains("ERROR :Invalid credentials", await old.ReadUntilClosedAsync(Timeout));
        var fresh = await AttachAsync("alpha", "new-pw");
        await fresh.ExpectAsync(l => IrcMessageParser.Parse(l).Command is "376" or "422", Timeout);
    }

    [Fact]
    public async Task Reload_ListenChange_IsIgnoredWithWarning()
    {
        var host = await StartHostAsync(Config(Alpha()));
        await AcceptRegisteredAsync(_alphaServer);
        int port = host.Port;

        var next = Config(Alpha());
        next.Listen = new ListenConfig { Address = "127.0.0.1", Port = 1 };
        await host.ReloadAsync(next, CancellationToken.None);

        Assert.Equal(port, host.Port);
        Assert.Contains("listen", _log.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("restart", _log.ToString(), StringComparison.OrdinalIgnoreCase);
        await AttachRegisteredAsync("alpha");
    }

    [Fact]
    public async Task Reload_InvalidConfig_KeepsCurrent()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "bouncer.json");
        Config(Alpha()).Save(path);
        var output = new StringWriter();
        var errors = new StringWriter();
        var console = new CliConsole(new StringReader(""), output, errors, InputIsTerminal: false);
        var reloads = new ReloadSignal();
        using var shutdown = new CancellationTokenSource();

        var run = BouncerCli.RunAsync(["run", "--config", path], console, shutdown.Token, reloads);
        var alpha = await AcceptRegisteredAsync(_alphaServer);

        // Invalid: an empty user. The new network in it must not be connected.
        var invalid = Config(Alpha(), Beta());
        invalid.User = "";
        invalid.Save(path);
        await reloads.RequestAsync().WaitAsync(Timeout);
        Assert.Contains("must not be empty", errors.ToString());
        await Assert.ThrowsAsync<TimeoutException>(() => _betaServer.AcceptAsync(Quiet));

        // Still running with the old config, and a later valid reload applies.
        Config(Alpha(), Beta()).Save(path);
        await reloads.RequestAsync().WaitAsync(Timeout);
        await AcceptRegisteredAsync(_betaServer);

        await shutdown.CancelAsync();
        var sent = await ReadThroughAsync(alpha, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal("QUIT :sexyirc-bouncer shutting down", sent[^1]); // the first QUIT alpha ever saw
        alpha.Drop();
        Assert.Equal(0, await run.WaitAsync(Timeout));
    }
}
