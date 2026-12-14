using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer.Downstream;

/// <summary>
/// TLS listener for downstream IRC clients. Every accepted connection runs as its own
/// <see cref="DownstreamSession"/>; a failing client (bad handshake, bad credentials, abrupt disconnect)
/// only ends its own session.
/// <para>
/// Also the relay between clients of the same network: every upstream line is queued, in order, to each
/// attached session, and the clients' own messages are shared with the other sessions (see
/// <see cref="ExpectEcho"/> and <see cref="RelayOwnMessage"/>).
/// </para>
/// <para>
/// The configuration and the set of networks can be replaced while running (<see cref="UpdateNetworksAsync"/>,
/// the bouncer's hot reload): new connections use the current ones, and clients of a network that went away are
/// closed with an <c>ERROR</c>.
/// </para>
/// </summary>
public sealed class DownstreamListener : IAsyncDisposable
{
    /// <summary>Most outgoing messages awaiting their upstream echo per network; older ones are forgotten.</summary>
    private const int MaxPendingEchoes = 64;
    /// <summary>Default for <see cref="MaxUnregisteredSessions"/>.</summary>
    internal const int DefaultMaxUnregisteredSessions = 32;
    /// <summary>Default for <see cref="RegistrationTimeout"/>.</summary>
    internal static readonly TimeSpan DefaultRegistrationTimeout = TimeSpan.FromSeconds(30);
    /// <summary>Pause after a failed accept, so a persistent error (e.g. out of file descriptors) does not spin.</summary>
    private static readonly TimeSpan AcceptFailureDelay = TimeSpan.FromSeconds(1);

    /// <summary>How long a client being closed (its network removed or restarted) gets to receive the ERROR.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Listen settings: fixed at construction, a reload cannot move the bound socket.</summary>
    private readonly ListenConfig _listen;
    private readonly X509Certificate2 _certificate;
    private readonly HistoryStore _history;
    private readonly BouncerState _state;
    private readonly ConcurrentDictionary<DownstreamSession, Task> _sessions = new();
    private readonly ConcurrentDictionary<UpstreamSession, NetworkRelay> _relays = new();
    /// <summary>Orders attaching a client against replacing the networks, so no client attaches to a retired network.</summary>
    private readonly object _networksLock = new();
    private volatile BouncerConfig _config;
    private volatile IReadOnlyDictionary<string, UpstreamSession> _networks;
    private readonly object _startLock = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public DownstreamListener(BouncerConfig config, X509Certificate2 cert, IReadOnlyDictionary<string, UpstreamSession> networks,
        HistoryStore history, BouncerState state)
    {
        _listen = config.Listen;
        _config = config;
        _certificate = cert;
        _networks = networks;
        _history = history;
        _state = state;
        foreach (var upstream in networks.Values.Distinct()) AddRelay(upstream);
    }

    private void AddRelay(UpstreamSession upstream)
    {
        var relay = new NetworkRelay();
        relay.Handler = m => OnUpstreamLine(upstream, relay, m);
        if (_relays.TryAdd(upstream, relay)) upstream.LineReceived += relay.Handler;
    }

    /// <summary>The <see cref="DownstreamSession.UpstreamCaps"/> some served upstream has enabled (a client's network is not known yet at CAP LS).</summary>
    internal IReadOnlySet<string> UpstreamCapsAvailable()
    {
        var available = new HashSet<string>(StringComparer.Ordinal);
        foreach (var upstream in _networks.Values.Distinct())
            if (upstream.Client is { } client)
                foreach (string cap in DownstreamSession.Snapshot(() => client.EnabledCaps))
                    if (DownstreamSession.UpstreamCaps.Contains(cap)) available.Add(cap);
        return available;
    }

    /// <summary>True when <paramref name="network"/> is currently served.</summary>
    internal bool HasNetwork(string network) => _networks.ContainsKey(network);

    /// <summary>
    /// Looks up <paramref name="network"/> and, if it is served, runs <paramref name="attach"/> with its session
    /// while no <see cref="UpdateNetworksAsync"/> can retire it. Null when the network is unknown.
    /// </summary>
    internal UpstreamSession? Attach(string network, Action<UpstreamSession> attach)
    {
        lock (_networksLock)
        {
            if (!_networks.TryGetValue(network, out var upstream)) return null;
            attach(upstream);
            return upstream;
        }
    }

    /// <summary>
    /// Switches to <paramref name="config"/> and <paramref name="networks"/> (the listen settings are kept): new
    /// upstreams start being relayed, and every network in <paramref name="retired"/> stops being relayed and its
    /// clients get <c>ERROR :&lt;reason&gt;</c> and are closed. Completes once those clients are closed.
    /// </summary>
    internal async Task UpdateNetworksAsync(BouncerConfig config, IReadOnlyDictionary<string, UpstreamSession> networks,
        IReadOnlyCollection<(UpstreamSession Upstream, string Reason)> retired)
    {
        var closing = new List<Task>();
        lock (_networksLock)
        {
            foreach (var upstream in networks.Values.Distinct()) AddRelay(upstream);
            _config = config;
            _networks = networks;
            foreach (var (upstream, reason) in retired)
            {
                if (_relays.TryRemove(upstream, out var relay)) upstream.LineReceived -= relay.Handler;
                foreach (var session in _sessions.Keys.Where(s => ReferenceEquals(s.Upstream, upstream)))
                    closing.Add(session.CloseWithErrorAsync(reason, CloseTimeout));
            }
        }
        await Task.WhenAll(closing).ConfigureAwait(false);
    }

    /// <summary>Per-network relay state. <see cref="Lock"/> orders queueing so every session sees one sequence.</summary>
    private sealed class NetworkRelay
    {
        public readonly object Lock = new();
        public readonly LinkedList<PendingEcho> PendingEchoes = new();
        public Action<IrcMessage> Handler = null!;
    }

    private sealed record PendingEcho(DownstreamSession Sender, string Command, string Target, string Text);

    private IEnumerable<DownstreamSession> AttachedTo(UpstreamSession upstream) =>
        _sessions.Keys.Where(s => s.IsAttached && ReferenceEquals(s.Upstream, upstream));

    /// <summary>
    /// Upstream line → every attached session of that network. A line that is the upstream's echo of a
    /// message one of our clients sent goes to that client only if it negotiated <c>echo-message</c>.
    /// </summary>
    private void OnUpstreamLine(UpstreamSession upstream, NetworkRelay relay, IrcMessage m)
    {
        var time = DownstreamSession.TimeOf(m);
        lock (relay.Lock)
        {
            var sender = TakeEchoSender(upstream, relay, m);
            foreach (var session in AttachedTo(upstream))
            {
                bool own = ReferenceEquals(session, sender) && !session.WantsEcho;
                session.Enqueue(new DownstreamSession.Delivery(own ? null : m, time));
            }
        }
    }

    /// <summary>
    /// The session whose outgoing message <paramref name="m"/> echoes, matched first-in first-out on command,
    /// target and text. Limitation: if two clients send the same text to the same target at the same moment, the
    /// echoes may be attributed in the wrong order (each client still sees exactly one copy); a server that
    /// rewrites the text (e.g. strips colours) is not matched and the echo goes to every client.
    /// </summary>
    private static DownstreamSession? TakeEchoSender(UpstreamSession upstream, NetworkRelay relay, IrcMessage m)
    {
        if (m.Command is not ("PRIVMSG" or "NOTICE") || relay.PendingEchoes.Count == 0) return null;
        string? nick = upstream.Client?.Nick;
        if (nick is null || !string.Equals(m.SourceNick, nick, StringComparison.OrdinalIgnoreCase)) return null;
        string? target = m.GetParam(0);
        string? text = m.GetParam(1);
        for (var node = relay.PendingEchoes.First; node is not null; node = node.Next)
        {
            var p = node.Value;
            if (p.Command == m.Command && string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Text, text, StringComparison.Ordinal))
            {
                relay.PendingEchoes.Remove(node);
                return p.Sender;
            }
        }
        return null;
    }

    /// <summary>Remembers that <paramref name="sender"/> sent a message whose echo the upstream will deliver.</summary>
    internal void ExpectEcho(DownstreamSession sender, string command, string target, string text)
    {
        if (sender.Upstream is not { } upstream || !_relays.TryGetValue(upstream, out var relay)) return;
        lock (relay.Lock)
        {
            if (relay.PendingEchoes.Count >= MaxPendingEchoes) relay.PendingEchoes.RemoveFirst();
            relay.PendingEchoes.AddLast(new PendingEcho(sender, command, target, text));
        }
    }

    /// <summary>
    /// For upstreams without <c>echo-message</c>: stores the bouncer-made echo of <paramref name="sender"/>'s
    /// message under <paramref name="target"/> (the channel, or the recipient nick) and queues it to the other
    /// sessions of the network, and to the sender only if it negotiated <c>echo-message</c>.
    /// </summary>
    internal void RelayOwnMessage(DownstreamSession sender, UpstreamSession upstream, string target, IrcMessage echo)
    {
        if (!_relays.TryGetValue(upstream, out var relay)) return;
        var time = DownstreamSession.TimeOf(echo);
        lock (relay.Lock)
        {
            try
            {
                // The echo's time is the bouncer's own stamp: identical pasted lines are distinct messages.
                _history.Append(upstream.NetworkName, target, echo, stampedByBouncer: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"sexyirc-bouncer: [{upstream.NetworkName}] cannot write history for {target}: {e.Message}");
            }
            foreach (var session in AttachedTo(upstream))
            {
                bool own = ReferenceEquals(session, sender) && !session.WantsEcho;
                session.Enqueue(new DownstreamSession.Delivery(own ? null : echo, time));
            }
        }
    }

    /// <summary>
    /// Time a new connection has to finish the TLS handshake and authenticate before it is closed. Read on each
    /// accept (settable for tests).
    /// </summary>
    internal TimeSpan RegistrationTimeout { get; set; } = DefaultRegistrationTimeout;

    /// <summary>Clock of the registration deadline; read on each accept (settable for tests).</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>Connections still handshaking or registering beyond which new ones are closed immediately.</summary>
    internal int MaxUnregisteredSessions { get; set; } = DefaultMaxUnregisteredSessions;

    /// <summary>The port actually bound (meaningful with <c>Listen.Port = 0</c>); valid once <see cref="StartAsync"/> returned.</summary>
    public int Port => _listener is { } l
        ? ((IPEndPoint)l.LocalEndpoint).Port
        : throw new InvalidOperationException("Listener not started.");

    /// <summary>Connected clients, registered or still registering (a snapshot).</summary>
    public IReadOnlyCollection<DownstreamSession> Sessions => _sessions.Keys.ToArray();

    /// <summary>
    /// Binds the listen address synchronously (so <see cref="Port"/> is valid on return) and returns the accept
    /// loop, which runs until <paramref name="ct"/> is cancelled or the listener is disposed.
    /// </summary>
    public Task StartAsync(CancellationToken ct)
    {
        lock (_startLock)
        {
            if (_loop is not null) throw new InvalidOperationException("Listener already started.");
            var address = IPAddress.Parse(_listen.Address);
            var listener = new TcpListener(address, _listen.Port);
            if (address.Equals(IPAddress.IPv6Any)) listener.Server.DualMode = true;
            listener.Start();
            _listener = listener;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _loop = AcceptLoopAsync(listener, _cts.Token);
            return _loop;
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient tcp;
                try
                {
                    tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (SocketException e) when (!ct.IsCancellationRequested)
                {
                    // A connection reset before accept completed, fd exhaustion, …: keep listening, but
                    // pause so a persistent failure does not spin the CPU and flood the log.
                    Console.Error.WriteLine($"sexyirc-bouncer: accept failed: {e.Message}");
                    await Task.Delay(AcceptFailureDelay, ct).ConfigureAwait(false);
                    continue;
                }

                // Unauthenticated connections cost a socket, a TLS session and possibly a password check:
                // bound them so an internet-exposed listener cannot be exhausted before anyone logs in.
                if (_sessions.Keys.Count(s => !s.IsRegistered) >= MaxUnregisteredSessions)
                {
                    tcp.Dispose();
                    continue;
                }

                var session = new DownstreamSession(tcp, _config, _certificate, _history, _state, this,
                    RegistrationTimeout, Time);
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _sessions[session] = done.Task;
                _ = RunSessionAsync(session, done, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested) { }
        finally
        {
            listener.Stop();
        }
    }

    private async Task RunSessionAsync(DownstreamSession session, TaskCompletionSource done, CancellationToken ct)
    {
        try
        {
            await session.RunAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Never let one client's failure escape to the listener.
            Console.Error.WriteLine($"sexyirc-bouncer: client session failed: {e.Message}");
        }
        finally
        {
            _sessions.TryRemove(session, out _);
            await session.DisposeAsync().ConfigureAwait(false);
            done.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_startLock)
        {
            loop = _loop;
            _cts?.Cancel();
        }
        foreach (var (upstream, relay) in _relays) upstream.LineReceived -= relay.Handler;
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        foreach (var (session, run) in _sessions)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            await run.ConfigureAwait(false);
        }
        _cts?.Dispose();
    }
}
