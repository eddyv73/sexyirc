using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class SessionManagerTests
{
    private readonly ManualTimeProvider time = new();
    private readonly List<(string Network, IrcClient Client, List<string> Sent)> clients = [];
    private readonly List<IrcConnectionOptions> optionsUsed = [];
    private int saves;
    // When set, uiPost queues instead of running inline (to observe what happens before the UI thread runs).
    private Queue<Action>? posted;

    private void Drain()
    {
        while (posted!.TryDequeue(out var a)) a();
    }

    private SessionManager Create(params NetworkEntry[] networks)
    {
        var config = new NetworkConfig { Nick = "nova", Networks = networks.ToList() };
        return Create(config);
    }

    private SessionManager Create(NetworkConfig config)
    {
        config.Nick = "nova";
        lastConfig = config;
        return new(config, options =>
        {
            var sent = new List<string>();
            var client = new IrcClient(options, sent.Add, time);
            clients.Add((options.DisplayName ?? options.Host, client, sent));
            optionsUsed.Add(options);
            return client;
        }, a => { if (posted is null) a(); else posted.Enqueue(a); }, time, _ => saves++);
    }

    private static NetworkEntry Net(string name, bool autoConnect = false) =>
        new() { Name = name, Host = $"irc.{name}.example", AutoConnect = autoConnect };

    private (IrcClient Client, List<string> Sent) Latest(string network)
    {
        var c = clients.Last(c => c.Network == network);
        return (c.Client, c.Sent);
    }

    private async Task<NetworkSession> ConnectRegistered(SessionManager m, string network)
    {
        var s = m.Sessions.Single(x => x.Entry.Name == network);
        await m.ConnectAsync(s);
        Latest(network).Client.Receive(":srv 001 nova :Welcome");
        return s;
    }

    private static Buffer BufferNamed(NetworkSession s, string name) =>
        s.Buffers.Single(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    // ---- multi-network --------------------------------------------------

    [Fact]
    public async Task ConnectingSecondNetwork_KeepsFirstConnected()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");

        Assert.Equal(SessionState.Connected, a.State);
        Assert.Equal(SessionState.Connected, b.State);
        Assert.DoesNotContain(Latest("alpha").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal(2, clients.Count);
    }

    [Fact]
    public async Task DisconnectOne_LeavesOthers()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");

        await m.DisconnectAsync(a);

        Assert.Equal(SessionState.Disconnected, a.State);
        Assert.Contains(Latest("alpha").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal(SessionState.Connected, b.State);
        Assert.DoesNotContain(Latest("beta").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Connect_WhenAlreadyConnected_KeepsTheConnection()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");

        await m.ConnectAsync(a);

        Assert.Single(clients);
        Assert.Equal(SessionState.Connected, a.State);
    }

    [Fact]
    public async Task ChannelMessage_GoesToItsBufferInItsNetwork()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");
        Latest("alpha").Client.Receive(":nova!u@h JOIN #lobby");
        Latest("beta").Client.Receive(":nova!u@h JOIN #lobby");

        Latest("alpha").Client.Receive(":bob!u@h PRIVMSG #lobby :hola \u0002nova\u0002 \u000304rojo\u0003");

        var inA = BufferNamed(a, "#lobby");
        var inB = BufferNamed(b, "#lobby");
        Assert.NotSame(inA, inB);
        Assert.Equal("alpha", inA.Network);
        var line = inA.Lines.Single(l => l.Kind == LineKind.Message);
        Assert.Equal("bob", line.Nick);
        Assert.Equal("hola nova rojo", line.Text);
        Assert.True(line.IsMention);
        Assert.DoesNotContain(inB.Lines, l => l.Kind == LineKind.Message);
    }

    [Fact]
    public async Task ChannelMessage_KeepsServerTimeAndHistoryFlag()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var c = Latest("alpha").Client;
        c.Receive(":nova!u@h JOIN #lobby");

        c.Receive(":srv BATCH +h1 chathistory #lobby");
        c.Receive("@batch=h1;time=2026-10-27T23:10:00.000Z :bob!u@h PRIVMSG #lobby :antes");
        c.Receive(":srv BATCH -h1");
        c.Receive(":bob!u@h PRIVMSG #lobby :ahora");

        var lines = BufferNamed(a, "#lobby").Lines.Where(l => l.Kind == LineKind.Message).ToList();
        Assert.True(lines[0].IsHistory);
        Assert.Equal(new DateTimeOffset(2026, 10, 27, 23, 10, 0, TimeSpan.Zero), lines[0].Time);
        Assert.False(lines[1].IsHistory);
    }

    [Fact]
    public async Task ServerNotice_GoesToServerBuffer()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var c = Latest("alpha").Client;

        c.Receive(":srv 372 nova :- bienvenida \u0002motd\u0002");
        c.Receive(":irc.alpha.example NOTICE nova :*** Looking up your hostname");

        Assert.Contains(a.ServerBuffer.Lines, l => l.Text == "- bienvenida motd");
        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.Notice && l.Text == "*** Looking up your hostname");
        Assert.Empty(a.Buffers);
    }

    [Fact]
    public async Task QueryFromOther_OpensQueryBuffer()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");

        Latest("alpha").Client.Receive(":bob!u@h PRIVMSG nova :hola nova");

        var q = BufferNamed(a, "bob");
        Assert.Equal(BufferKind.Query, q.Kind);
        var line = Assert.Single(q.Lines);
        Assert.Equal("hola nova", line.Text);
        Assert.False(line.IsSelf);
        Assert.Equal(1, q.Unread);
    }

    [Fact]
    public async Task SelfPrivmsgEcho_GoesToRecipientQuery()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");

        Latest("alpha").Client.Receive(":nova!u@h PRIVMSG bob :hola bob");

        var q = BufferNamed(a, "bob");
        var line = Assert.Single(q.Lines);
        Assert.True(line.IsSelf);
        Assert.Equal("nova", line.Nick);
        Assert.DoesNotContain(a.Buffers, b => b.Name == "nova");
        Assert.Equal(0, q.Unread);
    }

    [Fact]
    public async Task Send_WritesPrivmsgAndEchoesIntoBuffer()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var q = a.OpenQuery("bob");
        Assert.Same(q, a.OpenQuery("Bob"));

        a.Send(q, "qué tal");

        Assert.Contains("PRIVMSG bob :qué tal", Latest("alpha").Sent);
        Assert.True(Assert.Single(q.Lines).IsSelf);
    }

    [Fact]
    public async Task QuitAndNick_GoOnlyToChannelsWhereTheNickIs()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var c = Latest("alpha").Client;
        c.Receive(":nova!u@h JOIN #uno");
        c.Receive(":nova!u@h JOIN #dos");
        c.Receive(":bob!u@h JOIN #uno");
        c.Receive(":dave!u@h JOIN #dos");

        c.Receive(":bob!u@h QUIT :adiós");
        c.Receive(":dave!u@h NICK davo");

        Assert.Contains(BufferNamed(a, "#uno").Lines, l => l.Kind == LineKind.Quit && l.Nick == "bob");
        Assert.DoesNotContain(BufferNamed(a, "#dos").Lines, l => l.Kind == LineKind.Quit);
        Assert.Contains(BufferNamed(a, "#dos").Lines, l => l.Kind == LineKind.Nick && l.Text.Contains("davo"));
        Assert.DoesNotContain(BufferNamed(a, "#uno").Lines, l => l.Kind == LineKind.Nick);
        Assert.Contains(a.UsersOf(BufferNamed(a, "#dos")), u => u.Nick == "davo");
    }

    [Fact]
    public async Task Topic_SetsBufferTopic()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var c = Latest("alpha").Client;
        c.Receive(":nova!u@h JOIN #uno");

        c.Receive(":srv 332 nova #uno :\u0002bienvenidos\u0002");

        Assert.Equal("bienvenidos", BufferNamed(a, "#uno").Topic);
        Assert.Contains(BufferNamed(a, "#uno").Lines, l => l.Kind == LineKind.Topic);
    }

    // ---- navigation -----------------------------------------------------

    [Fact]
    public async Task BufferByIndex_IsOneBased_ExcludesServer()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        Latest("alpha").Client.Receive(":nova!u@h JOIN #a");
        Latest("alpha").Client.Receive(":nova!u@h JOIN #b");

        Assert.Equal("#a", m.BufferByIndex(a, 1)?.Name);
        Assert.Equal("#b", m.BufferByIndex(a, 2)?.Name);
        Assert.Null(m.BufferByIndex(a, 3));
        Assert.Null(m.BufferByIndex(a, 0));
    }

    [Fact]
    public async Task Step_WrapsAcrossNetworks()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");
        Latest("alpha").Client.Receive(":nova!u@h JOIN #a");
        Latest("beta").Client.Receive(":nova!u@h JOIN #b");

        Assert.Equal(
            new[] { a.ServerBuffer, BufferNamed(a, "#a"), b.ServerBuffer, BufferNamed(b, "#b") },
            m.AllBuffers.ToArray());

        m.Active = BufferNamed(b, "#b");
        Assert.True(BufferNamed(b, "#b").IsOpen);

        Assert.Same(a.ServerBuffer, m.Step(1));
        Assert.Same(a.ServerBuffer, m.Active);
        Assert.False(BufferNamed(b, "#b").IsOpen);
        Assert.True(a.ServerBuffer.IsOpen);

        Assert.Same(BufferNamed(b, "#b"), m.Step(-1));
        Assert.Same(b.ServerBuffer, m.Step(-1));
    }

    // ---- autoconnect ----------------------------------------------------

    [Fact]
    public async Task AutoConnect_PersistsAndConnectAutoConnectsOnlyThose()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = m.Sessions[0];

        await m.ConnectAsync(a);
        Assert.True(a.Entry.AutoConnect);
        Assert.Equal(1, saves);

        await m.DisconnectAsync(a);
        Assert.False(a.Entry.AutoConnect);
        Assert.Equal(2, saves);

        // Persisted through the JSON config, then a new manager connects only the marked ones.
        var path = Path.Combine(Path.GetTempPath(), $"sexyirc-autoconnect-{Guid.NewGuid():N}.json");
        try
        {
            new NetworkConfig { Networks = [Net("alpha", autoConnect: true), Net("beta"), Net("gamma", autoConnect: true)] }
                .Save(path);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<NetworkConfig>(File.ReadAllText(path))!;
            Assert.Equal(new[] { true, false, true }, loaded.Networks.Select(n => n.AutoConnect));

            clients.Clear();
            var m2 = Create(loaded);
            await m2.ConnectAutoAsync();

            Assert.Equal(new[] { "alpha", "gamma" }, clients.Select(c => c.Network).Order());
            Assert.Equal(SessionState.Disconnected, m2.Sessions[1].State);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Accent_DefaultsToGreen()
    {
        Assert.Equal("#7EE08A", new NetworkConfig().Accent);
    }

    // ---- reconnect ------------------------------------------------------

    [Fact]
    public async Task UnexpectedDrop_OfAutoConnectNetwork_ReconnectsWithBackoff()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");

        Latest("alpha").Client.Receive("ERROR :Network restarting");
        Latest("alpha").Client.SimulateDisconnect("Connection closed by server.");

        Assert.Equal(SessionState.Disconnected, a.State);
        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.System && l.Text.Contains("1 s"));
        time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Single(clients);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, clients.Count);

        // Fails again before registering: the next wait doubles.
        Latest("alpha").Client.SimulateDisconnect("Connection refused");
        time.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Equal(2, clients.Count);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(3, clients.Count);

        // Registering resets the backoff.
        Latest("alpha").Client.Receive(":srv 001 nova :Welcome");
        Assert.Equal(SessionState.Connected, a.State);
        Latest("alpha").Client.SimulateDisconnect("Connection closed by server.");
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(4, clients.Count);
    }

    [Fact]
    public async Task ReconnectBackoff_IsCappedAtSixtySeconds()
    {
        var m = Create(Net("alpha"));
        await ConnectRegistered(m, "alpha");

        foreach (var seconds in new[] { 1, 2, 4, 8, 16, 32, 60, 60 })
        {
            int before = clients.Count;
            Latest("alpha").Client.SimulateDisconnect("boom");
            time.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
            Assert.Equal(before, clients.Count);
            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(before + 1, clients.Count);
        }
    }

    [Fact]
    public async Task ManualDisconnect_CancelsPendingReconnect()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        Latest("alpha").Client.SimulateDisconnect("boom");

        await m.DisconnectAsync(a);
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.Single(clients);
        Assert.Equal(SessionState.Disconnected, a.State);
    }

    [Fact]
    public async Task Drop_WithoutAutoConnect_DoesNotReconnect()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        await a.ConnectAsync();                       // session-level connect leaves AutoConnect false
        Latest("alpha").Client.Receive(":srv 001 nova :Welcome");

        Latest("alpha").Client.SimulateDisconnect("boom");
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.Single(clients);
    }

    // ---- lag, via -------------------------------------------------------

    [Fact]
    public async Task LagPing_IsSentEvery30sToConnectedSessionsOnly()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");

        time.Advance(TimeSpan.FromSeconds(29));
        Assert.DoesNotContain(Latest("alpha").Sent, l => l.StartsWith("PING :sexyirc-lag-", StringComparison.Ordinal));
        time.Advance(TimeSpan.FromSeconds(1));
        var ping = Latest("alpha").Sent.Last(l => l.StartsWith("PING :sexyirc-lag-", StringComparison.Ordinal));

        time.Advance(TimeSpan.FromMilliseconds(15));
        Latest("alpha").Client.Receive($":srv PONG srv :{ping["PING :".Length..]}");
        Assert.Equal(TimeSpan.FromMilliseconds(15), a.Lag);
        Assert.DoesNotContain(clients, c => c.Network == "beta");
    }

    [Fact]
    public void Via_DescribesTheRoute()
    {
        var config = new NetworkConfig
        {
            Networks =
            [
                Net("direct"),
                new NetworkEntry { Name = "remote", ViaBouncer = true, BouncerHost = "bnc.example" },
                new NetworkEntry { Name = "local", UseLocalBouncer = true },
            ],
            LocalBouncer = { Enabled = true },
        };
        var m = Create(config);

        Assert.Equal("directo", m.Sessions[0].Via);
        Assert.Equal("bnc bnc.example", m.Sessions[1].Via);
        Assert.Equal(LocalBouncerManager.IsSupported ? "bnc local" : "directo", m.Sessions[2].Via);
    }

    // ---- fix round 1 ----------------------------------------------------

    [Fact]
    public async Task OverlappingConnects_LeaveExactlyOneLiveClient()
    {
        var m = Create(Net("alpha"));
        var s = m.Sessions[0];
        var gates = new List<TaskCompletionSource<IrcConnectionOptions>>();
        s.ResolveOptions = _ =>
        {
            var gate = new TaskCompletionSource<IrcConnectionOptions>();
            gates.Add(gate);
            return gate.Task;
        };
        var options = new IrcConnectionOptions { Host = "irc.alpha.example", Nick = "nova", DisplayName = "alpha" };

        var first = m.ConnectAsync(s);                 // slow: e.g. the local bouncer is starting
        var doubleClick = m.ConnectAsync(s);
        Assert.Single(gates);                          // the second click does not start another attempt

        await m.DisconnectAsync(s);                    // disconnect, then connect again, while the first still prepares
        var again = m.ConnectAsync(s);
        Assert.Equal(2, gates.Count);

        gates[1].SetResult(options);
        await again;
        gates[0].SetResult(options);                   // the superseded attempt resolves late
        await Task.WhenAll(first, doubleClick);

        Assert.Single(clients);
        Latest("alpha").Client.Receive(":srv 001 nova :Welcome");
        Assert.Equal(SessionState.Connected, s.State);
    }

    [Fact]
    public async Task UsersOf_IsTheSnapshotPostedToTheUiThread()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        var c = Latest("alpha").Client;
        c.Receive(":nova!u@h JOIN #uno");
        c.Receive(":srv 353 nova = #uno :@nova bob +dave");
        c.Receive(":srv 366 nova #uno :End of /NAMES list.");
        var uno = BufferNamed(a, "#uno");
        Assert.Equal(new[] { "@nova", "+dave", "bob" }, a.UsersOf(uno).Select(u => u.Display));

        posted = new Queue<Action>();
        c.Receive(":bob!u@h PART #uno");
        c.Receive(":dave!u@h NICK davo");
        c.Receive(":eve!u@h JOIN #uno");

        // The client changed already, but the UI thread has not run the events: UsersOf does not read the client.
        Assert.Equal(new[] { "@nova", "+dave", "bob" }, a.UsersOf(uno).Select(u => u.Display));
        Drain();
        Assert.Equal(new[] { "@nova", "+davo", "eve" }, a.UsersOf(uno).Select(u => u.Display));
    }

    [Fact]
    public async Task NoticeFromWelcomeServerName_GoesToServerBuffer()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        await m.ConnectAsync(a);
        Latest("alpha").Client.Receive(":sexyirc-bouncer 001 nova :Welcome");

        Latest("alpha").Client.Receive(":sexyirc-bouncer NOTICE nova :red reiniciada");

        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.Notice && l.Text == "red reiniciada");
        Assert.Empty(a.Buffers);
    }

    [Fact]
    public async Task AddNetwork_CreatesASessionAndPersists_OthersStayConnected()
    {
        var m = Create(Net("alpha"));
        var a = await ConnectRegistered(m, "alpha");
        int savesBefore = saves;

        var beta = Net("beta");
        var b = m.AddNetwork(beta);

        Assert.Same(beta, b.Entry);
        Assert.Equal(new[] { a, b }, m.Sessions.ToArray());
        Assert.Contains(beta, ConfigNetworks);
        Assert.Equal(savesBefore + 1, saves);

        await ConnectRegistered(m, "beta");
        Assert.Equal(SessionState.Connected, a.State);
        Assert.Equal(SessionState.Connected, b.State);
    }

    [Fact]
    public async Task RemoveNetwork_DisconnectsAndForgetsIt_OthersStayConnected()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");
        m.Active = b.ServerBuffer;
        int savesBefore = saves;

        await m.RemoveNetworkAsync(b);

        Assert.Equal(new[] { a }, m.Sessions.ToArray());
        Assert.Equal(new[] { "alpha" }, ConfigNetworks.Select(n => n.Name));
        Assert.True(saves > savesBefore);
        Assert.Null(m.Active);
        Assert.Contains(Latest("beta").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal(SessionState.Connected, a.State);
        Assert.DoesNotContain(Latest("alpha").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));

        time.Advance(TimeSpan.FromMinutes(5));         // no reconnect of the removed network
        Assert.Single(clients, x => x.Network == "beta");
    }

    [Fact]
    public async Task UpdateNetwork_ReconnectsConnectedOneWithNewSettings_KeepsBuffers()
    {
        var m = Create(Net("alpha"), Net("beta"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");
        Latest("alpha").Client.Receive(":nova!u@h JOIN #x");
        var x = BufferNamed(a, "#x");
        var oldClient = Latest("alpha");

        var updated = new NetworkEntry { Name = "alpha2", Host = "irc.new.example" };
        await m.UpdateNetworkAsync(a, updated);

        Assert.Same(updated, a.Entry);
        Assert.True(updated.AutoConnect);              // kept from the old entry
        Assert.Contains(updated, ConfigNetworks);
        Assert.Contains(oldClient.Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal("irc.new.example", optionsUsed[^1].Host);
        Latest("alpha2").Client.Receive(":srv 001 nova :Welcome");
        Assert.Equal(SessionState.Connected, a.State);
        Assert.Same(x, BufferNamed(a, "#x"));
        Assert.Equal("alpha2", x.Network);
        Assert.Equal("alpha2", a.ServerBuffer.Name);
        Assert.Equal(SessionState.Connected, b.State);
        Assert.DoesNotContain(Latest("beta").Sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateNetwork_WhenDisconnected_DoesNotConnect()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];

        await m.UpdateNetworkAsync(a, new NetworkEntry { Name = "alpha", Host = "irc.new.example" });

        Assert.Empty(clients);
        Assert.Equal(SessionState.Disconnected, a.State);
    }

    // ---- final review: permanent failures, disconnect offer, pre-001 notices ----

    private static Func<NetworkEntry, Task<IrcConnectionOptions>> Refuse(string message, bool transient, Action onCall) =>
        _ =>
        {
            onCall();
            return Task.FromException<IrcConnectionOptions>(new NetworkSession.ConnectRefusedException(message, transient));
        };

    [Fact]
    public async Task PermanentRefusal_StaysFailed_DoesNotRetry()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        int attempts = 0;
        a.ResolveOptions = Refuse("No se encontró sexyirc-bouncer junto a la app", transient: false, () => attempts++);

        await m.ConnectAsync(a);
        time.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(1, attempts);
        Assert.Equal(SessionState.Failed, a.State);
        Assert.Equal("No se encontró sexyirc-bouncer junto a la app", a.StateDetail);
        Assert.False(a.RetryPending);
        Assert.DoesNotContain(a.ServerBuffer.Lines, l => l.Text.StartsWith("Reconectando", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TransientRefusal_LocalBouncerDidNotAnswer_Retries()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        int attempts = 0;
        a.ResolveOptions = Refuse("El bouncer local no respondió; revisa bouncer.log", transient: true, () => attempts++);

        await m.ConnectAsync(a);
        Assert.True(a.RetryPending);
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task OffersDisconnect_WhileAutoConnectOrRetryPending_AndDisconnectStopsIt()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        Assert.False(a.OffersDisconnect);

        // Failed for good, but still marked to connect at start: the user must be able to stop it.
        int attempts = 0;
        a.ResolveOptions = Refuse("Indica la dirección del bouncer.", transient: false, () => attempts++);
        await m.ConnectAsync(a);
        Assert.Equal(SessionState.Failed, a.State);
        Assert.True(a.OffersDisconnect);
        Assert.True(PaletteSearch.OffersDisconnect(a));

        await m.DisconnectAsync(a);
        Assert.False(a.Entry.AutoConnect);
        Assert.False(a.OffersDisconnect);

        // Dropped and waiting to reconnect: disconnecting cancels the retry.
        a.ResolveOptions = null;
        var b = await ConnectRegistered(m, "alpha");
        Latest("alpha").Client.SimulateDisconnect("boom");
        Assert.Equal(SessionState.Disconnected, b.State);
        Assert.True(b.RetryPending);
        Assert.True(b.OffersDisconnect);
        int before = clients.Count;
        await m.DisconnectAsync(b);
        Assert.False(b.RetryPending);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(before, clients.Count);
    }

    [Fact]
    public async Task NoticeBeforeWelcome_FromDotlessServer_GoesToServerBuffer()
    {
        var m = Create(Net("alpha"));
        var a = m.Sessions[0];
        await m.ConnectAsync(a);
        var c = Latest("alpha").Client;
        m.Active = a.ServerBuffer;

        c.Receive(":homelab NOTICE * :*** Looking up your hostname...");
        c.Receive(":homelab NOTICE AUTH :*** Checking Ident");
        c.Receive(":homelab NOTICE nova :*** Found your hostname");

        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.Notice && l.Text == "*** Looking up your hostname...");
        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.Notice && l.Text == "*** Checking Ident");
        Assert.Contains(a.ServerBuffer.Lines, l => l.Kind == LineKind.Notice && l.Text == "*** Found your hostname");
        Assert.Empty(a.Buffers);
        Assert.Same(a.ServerBuffer, m.Active);

        // After registration a notice from a nick still opens its query.
        c.Receive(":homelab 001 nova :Welcome");
        c.Receive(":bob!u@h NOTICE nova :hola");
        Assert.Equal(BufferKind.Query, BufferNamed(a, "bob").Kind);
    }

    // ---- closing the app ------------------------------------------------

    [Fact]
    public async Task QuitAll_SendsQuitToConnectedNetworks_KeepsAutoConnect()
    {
        var m = Create(Net("alpha"), Net("beta"), Net("gamma"));
        var a = await ConnectRegistered(m, "alpha");
        var b = await ConnectRegistered(m, "beta");
        int savesBefore = saves;

        await m.QuitAllAsync();

        Assert.Contains("QUIT :Leaving", Latest("alpha").Sent);
        Assert.Contains("QUIT :Leaving", Latest("beta").Sent);
        Assert.DoesNotContain(clients, c => c.Network == "gamma");
        Assert.True(a.Entry.AutoConnect);              // still reconnects at the next start
        Assert.True(b.Entry.AutoConnect);
        Assert.Equal(savesBefore, saves);
    }

    [Fact]
    public async Task QuitAll_StopsPendingReconnect()
    {
        var m = Create(Net("alpha", autoConnect: true));
        var a = await ConnectRegistered(m, "alpha");
        Latest("alpha").Client.SimulateDisconnect("boom");
        Assert.True(a.RetryPending);

        await m.QuitAllAsync();
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.False(a.RetryPending);
        Assert.Single(clients);
    }

    private NetworkConfig? lastConfig;
    private List<NetworkEntry> ConfigNetworks => lastConfig!.Networks;
}
