using System.Net;
using System.Security.Cryptography.X509Certificates;
using SexyIRC.Bouncer.Downstream;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer;

/// <summary>
/// One running bouncer: the certificate, the history store and state (both under the config directory), one
/// <see cref="UpstreamSession"/> per configured network and the TLS <see cref="DownstreamListener"/>.
/// Also prunes history (at start and hourly) and saves state shortly after upstream JOIN/PART.
/// <see cref="ReloadAsync"/> applies a new configuration in place (SIGHUP), touching only the networks that changed.
/// <see cref="DisposeAsync"/> is the graceful shutdown: clients are closed, every network gets a QUIT, state is saved.
/// </summary>
internal sealed class BouncerHost : IAsyncDisposable
{
    internal const string QuitMessage = "QUIT :sexyirc-bouncer shutting down";
    internal const string RemovedQuitMessage = "QUIT :sexyirc-bouncer: network removed";
    internal const string RestartingQuitMessage = "QUIT :sexyirc-bouncer: network restarting";
    /// <summary>ERROR text for the clients of a network removed by a reload.</summary>
    internal const string NetworkRemovedError = "Network removed";
    /// <summary>ERROR text for the clients of a network restarted by a reload (they reconnect and get the replay).</summary>
    internal const string NetworkRestartingError = "Network restarting";
    internal static readonly TimeSpan StateSaveDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);
    /// <summary>How long shutdown waits for a network to close the connection after our QUIT.</summary>
    private static readonly TimeSpan QuitGrace = TimeSpan.FromSeconds(3);

    private readonly TextWriter _log;
    private readonly CancellationTokenSource _cts;
    /// <summary>Serializes reloads with each other and with <see cref="DisposeAsync"/>.</summary>
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    /// <summary>Run loop of every live upstream session; only touched under <see cref="_reloadLock"/> (or before start).</summary>
    private readonly Dictionary<UpstreamSession, Task> _upstreamRuns = [];
    private readonly DownstreamListener _listener;
    private volatile BouncerConfig _config;
    /// <summary>Replaced, never mutated, on reload: readers always see a consistent set.</summary>
    private volatile Dictionary<string, UpstreamSession> _upstreams;
    private readonly Timer _saveTimer;
    private Task _listenerRun = Task.CompletedTask;
    private Task _pruneLoop = Task.CompletedTask;
    private int _disposed;

    private BouncerHost(BouncerConfig config, string configDir, TextWriter log)
    {
        _config = config;
        _log = TextWriter.Synchronized(log); // written from upstream read threads
        _cts = new CancellationTokenSource();
        Certificate = BouncerCertificate.LoadOrCreate(configDir);
        Fingerprint = CertificatePinning.Fingerprint(Certificate);
        History = new HistoryStore(Path.Combine(configDir, "history"));
        State = BouncerState.Load(Path.Combine(configDir, "state.json"));
        _saveTimer = new Timer(_ => SaveState(), null, Timeout.Infinite, Timeout.Infinite);

        _upstreams = new Dictionary<string, UpstreamSession>(StringComparer.OrdinalIgnoreCase);
        foreach (var network in config.Networks) _upstreams[network.Name] = CreateUpstream(network);
        _listener = new DownstreamListener(config, Certificate, _upstreams, History, State);
    }

    private UpstreamSession CreateUpstream(BouncerNetwork network)
    {
        var upstream = new UpstreamSession(network, History, State);
        upstream.LineReceived += m => OnUpstreamLine(upstream, m);
        return upstream;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256 fingerprint of the listener certificate (<c>AB:CD:…</c>), for clients to pin.</summary>
    public string Fingerprint { get; }

    /// <summary>The port actually listened on (meaningful with <c>listen.port = 0</c>).</summary>
    public int Port => _listener.Port;

    internal IReadOnlyDictionary<string, UpstreamSession> Upstreams => _upstreams;
    internal HistoryStore History { get; }
    internal BouncerState State { get; }

    /// <summary>
    /// Validates <paramref name="config"/>, loads or creates the certificate in <paramref name="configDir"/>, prints
    /// the fingerprint and listen address to <paramref name="log"/>, binds the listener and starts every network.
    /// </summary>
    /// <remarks>
    /// <paramref name="ct"/> only aborts startup. Once started the host runs until <see cref="DisposeAsync"/>, which is
    /// the graceful shutdown (cancelling the sessions directly would drop the networks without a QUIT).
    /// </remarks>
    /// <exception cref="BouncerConfigException">The configuration is not usable.</exception>
    public static Task<BouncerHost> StartAsync(BouncerConfig config, string configDir, TextWriter log, CancellationToken ct)
    {
        Validate(config);
        ct.ThrowIfCancellationRequested();
        var host = new BouncerHost(config, configDir, log);
        try
        {
            host.Start();
        }
        catch
        {
            host._cts.Dispose();
            host._saveTimer.Dispose();
            throw;
        }
        return Task.FromResult(host);
    }

    private void Start()
    {
        _log.WriteLine($"Fingerprint: {Fingerprint}");
        _listenerRun = _listener.StartAsync(_cts.Token);
        _log.WriteLine($"Listening on {FormatEndpoint(_config.Listen.Address, Port)}");
        _pruneLoop = PruneLoopAsync(_cts.Token);
        foreach (var upstream in _upstreams.Values) StartUpstream(upstream);
    }

    private void StartUpstream(UpstreamSession upstream)
    {
        _log.WriteLine($"[{upstream.NetworkName}] connecting");
        _upstreamRuns[upstream] = upstream.StartAsync(_cts.Token);
    }

    /// <summary>
    /// Applies <paramref name="newConfig"/> without dropping what did not change. Networks are matched by name:
    /// identical (every <see cref="BouncerNetwork"/> field equal, channel names ignoring case) keeps its session
    /// and clients; different is restarted (QUIT, new session; its clients get <c>ERROR :Network restarting</c>
    /// and reconnect); new is connected; missing is removed (QUIT, its clients get <c>ERROR :Network removed</c>).
    /// <c>user</c> and <c>passwordHash</c> apply to new connections, <c>retentionDays</c> to the next prune,
    /// <c>newClientBacklog</c> to new clients; a <c>listen</c> change is ignored (logged: it needs a restart).
    /// History and state stay the same objects.
    /// </summary>
    /// <remarks><paramref name="ct"/> only aborts waiting for another reload; once applying, it runs to the end.</remarks>
    /// <exception cref="BouncerConfigException">The configuration is not usable; nothing was changed.</exception>
    internal async Task<ReloadResult> ReloadAsync(BouncerConfig newConfig, CancellationToken ct)
    {
        Validate(newConfig);
        await _reloadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var current = _config;
            if (newConfig.Listen.Address != current.Listen.Address || newConfig.Listen.Port != current.Listen.Port)
                _log.WriteLine($"listen changed to {FormatEndpoint(newConfig.Listen.Address, newConfig.Listen.Port)}: " +
                               $"ignored until the bouncer is restarted, still listening on {FormatEndpoint(current.Listen.Address, Port)}");
            var config = new BouncerConfig
            {
                Listen = current.Listen,
                User = newConfig.User,
                PasswordHash = newConfig.PasswordHash,
                RetentionDays = newConfig.RetentionDays,
                NewClientBacklog = newConfig.NewClientBacklog,
                Networks = [.. newConfig.Networks],
            };

            var running = _upstreams;
            var previous = current.Networks.ToDictionary(n => n.Name, StringComparer.OrdinalIgnoreCase);
            var upstreams = new Dictionary<string, UpstreamSession>(StringComparer.OrdinalIgnoreCase);
            List<string> added = [], removed = [], restarted = [], unchanged = [];
            var retired = new List<(UpstreamSession Upstream, string Error, string Quit)>();
            var starting = new List<UpstreamSession>();
            foreach (var network in config.Networks)
            {
                if (previous.Remove(network.Name, out var old) && running.TryGetValue(old.Name, out var session))
                {
                    if (SameNetwork(old, network))
                    {
                        unchanged.Add(network.Name);
                        upstreams[network.Name] = session;
                        continue;
                    }
                    restarted.Add(network.Name);
                    retired.Add((session, NetworkRestartingError, RestartingQuitMessage));
                }
                else
                {
                    added.Add(network.Name);
                }
                var fresh = CreateUpstream(network);
                upstreams[network.Name] = fresh;
                starting.Add(fresh);
            }
            foreach (var old in previous.Values)
            {
                removed.Add(old.Name);
                if (running.TryGetValue(old.Name, out var session))
                    retired.Add((session, NetworkRemovedError, RemovedQuitMessage));
            }

            // Switch first (new clients see the new set, clients of retired networks are closed), then QUIT the
            // retired networks, then connect the new sessions, so a restarted network never holds two connections.
            _config = config;
            _upstreams = upstreams;
            await _listener.UpdateNetworksAsync(config, upstreams, retired.Select(r => (r.Upstream, r.Error)).ToList())
                .ConfigureAwait(false);
            foreach (var (upstream, _, _) in retired)
                _log.WriteLine($"[{upstream.NetworkName}] {(removed.Contains(upstream.NetworkName) ? "removed" : "restarting")}");
            await Task.WhenAll(retired.Select(r => QuitAsync(r.Upstream, r.Quit))).ConfigureAwait(false);
            foreach (var (upstream, _, _) in retired)
            {
                if (_upstreamRuns.Remove(upstream, out var run)) await IgnoreCancellation(run).ConfigureAwait(false);
            }
            foreach (var upstream in starting) StartUpstream(upstream);

            var result = new ReloadResult(added, removed, restarted, unchanged);
            _log.WriteLine($"Reloaded: {result}");
            return result;
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    /// <summary>Every field equal; channel names compared ignoring case (IRC channel names are case-insensitive).</summary>
    private static bool SameNetwork(BouncerNetwork a, BouncerNetwork b) =>
        a.Name == b.Name && a.Host == b.Host && a.Port == b.Port && a.Tls == b.Tls
        && a.AllowInvalidCertificate == b.AllowInvalidCertificate
        && a.Nick == b.Nick && a.User == b.User && a.RealName == b.RealName
        && a.Sasl?.Account == b.Sasl?.Account && a.Sasl?.Password == b.Sasl?.Password
        && (a.Sasl is null) == (b.Sasl is null)
        && a.Channels.SequenceEqual(b.Channels, StringComparer.OrdinalIgnoreCase);

    private static string FormatEndpoint(string address, int port) =>
        IPAddress.TryParse(address, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{address}]:{port}"
            : $"{address}:{port}";

    /// <summary>Rejects configurations the bouncer cannot run with, with a message naming the offending field.</summary>
    internal static void Validate(BouncerConfig config)
    {
        static bool BadName(string s) => s.Any(c => c is '/' or '@' || char.IsWhiteSpace(c));

        if (string.IsNullOrWhiteSpace(config.User))
            throw new BouncerConfigException("Bouncer config: \"user\" must not be empty.");
        if (BadName(config.User))
            throw new BouncerConfigException("Bouncer config: \"user\" must not contain '/', '@' or spaces.");
        if (string.IsNullOrWhiteSpace(config.PasswordHash))
            throw new BouncerConfigException(
                "Bouncer config: \"passwordHash\" must not be empty; generate one with: sexyirc-bouncer hash-password");
        if (config.Listen is null || !IPAddress.TryParse(config.Listen.Address, out _))
            throw new BouncerConfigException($"Bouncer config: \"listen.address\" is not an IP address: {config.Listen?.Address}");
        if (config.Listen.Port is < 0 or > 65535)
            throw new BouncerConfigException($"Bouncer config: \"listen.port\" out of range: {config.Listen.Port}");
        if (config.RetentionDays < 1)
            throw new BouncerConfigException("Bouncer config: \"retentionDays\" must be at least 1.");
        if (config.NewClientBacklog < 0)
            throw new BouncerConfigException("Bouncer config: \"newClientBacklog\" must not be negative.");
        if (config.Networks is not { Count: > 0 })
            throw new BouncerConfigException("Bouncer config: at least one network is required in \"networks\".");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in config.Networks)
        {
            if (string.IsNullOrWhiteSpace(n.Name) || BadName(n.Name))
                throw new BouncerConfigException($"Bouncer config: network name \"{n.Name}\" must be non-empty, without '/', '@' or spaces.");
            if (!names.Add(n.Name))
                throw new BouncerConfigException($"Bouncer config: Duplicate network name \"{n.Name}\".");
            if (string.IsNullOrWhiteSpace(n.Host))
                throw new BouncerConfigException($"Bouncer config: network \"{n.Name}\" has no \"host\".");
            if (n.Port is < 1 or > 65535)
                throw new BouncerConfigException($"Bouncer config: network \"{n.Name}\" port out of range: {n.Port}");
            if (string.IsNullOrWhiteSpace(n.Nick))
                throw new BouncerConfigException($"Bouncer config: network \"{n.Name}\" has no \"nick\".");
        }
    }

    // Upstream read thread: log own JOIN/PART and save state shortly after (debounced).
    private void OnUpstreamLine(UpstreamSession upstream, IrcMessage m)
    {
        if (m.Command is not ("JOIN" or "PART")) return;
        if (m.SourceNick is not { } nick || upstream.Client?.Nick is not { } self
            || !string.Equals(nick, self, StringComparison.OrdinalIgnoreCase))
            return;
        _log.WriteLine($"[{upstream.NetworkName}] {(m.Command == "JOIN" ? "joined" : "left")} {m.GetParam(0)}");
        ScheduleStateSave();
    }

    private void ScheduleStateSave()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { _saveTimer.Change(StateSaveDelay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void SaveState()
    {
        try
        {
            State.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"sexyirc-bouncer: cannot save state: {e.Message}");
        }
    }

    private async Task PruneLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Prune();
                await Task.Delay(PruneInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Prune()
    {
        try
        {
            History.Prune(DateTimeOffset.UtcNow.AddDays(-_config.RetentionDays));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"sexyirc-bouncer: cannot prune history: {e.Message}");
        }
    }

    /// <summary>Sends QUIT and waits (briefly) for the network to close the connection, then stops the session.</summary>
    private static async Task QuitAsync(UpstreamSession upstream, string quitMessage = QuitMessage)
    {
        if (upstream.IsRegistered)
        {
            upstream.Client?.Send(quitMessage);
            var deadline = DateTime.UtcNow + QuitGrace;
            // Stop as soon as the connection is gone, before the session's reconnect backoff (1 s) elapses.
            while (upstream.IsRegistered && DateTime.UtcNow < deadline)
                await Task.Delay(25).ConfigureAwait(false);
        }
        await upstream.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _reloadLock.WaitAsync().ConfigureAwait(false); // let a running reload finish; later ones see _disposed
        try
        {
            await _saveTimer.DisposeAsync().ConfigureAwait(false);

            // Clients first (each saves its "last delivered"), then the networks, then the final state save.
            await _listener.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAll(_upstreams.Values.Select(u => QuitAsync(u))).ConfigureAwait(false);
            await _cts.CancelAsync().ConfigureAwait(false);
            await IgnoreCancellation(_listenerRun).ConfigureAwait(false);
            await IgnoreCancellation(_pruneLoop).ConfigureAwait(false);
            foreach (var run in _upstreamRuns.Values) await IgnoreCancellation(run).ConfigureAwait(false);
            SaveState();
            _cts.Dispose();
            Certificate.Dispose();
        }
        finally
        {
            _reloadLock.Release(); // a reload queued behind us now throws ObjectDisposedException instead of hanging
        }
    }

    private static async Task IgnoreCancellation(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }
}

/// <summary>Network names by what a <see cref="BouncerHost.ReloadAsync"/> did with them.</summary>
internal sealed record ReloadResult(
    IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Restarted, IReadOnlyList<string> Unchanged)
{
    public override string ToString() =>
        $"added [{string.Join(", ", Added)}], removed [{string.Join(", ", Removed)}], " +
        $"restarted [{string.Join(", ", Restarted)}], unchanged [{string.Join(", ", Unchanged)}]";
}
