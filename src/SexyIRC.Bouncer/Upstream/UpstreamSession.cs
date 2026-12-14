using System.Globalization;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer.Upstream;

/// <summary>
/// The bouncer's connection to one configured network. Keeps an <see cref="IrcClient"/> connected
/// (a fresh one per attempt, exponential backoff between attempts), joins the effective channels after
/// registration, records upstream traffic into <see cref="HistoryStore"/> and raises
/// <see cref="LineReceived"/> for downstream clients.
/// </summary>
public sealed class UpstreamSession : IAsyncDisposable
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(300);
    /// <summary>Upstream silence after which a keepalive PING is sent.</summary>
    internal static readonly TimeSpan IdlePingAfter = TimeSpan.FromSeconds(120);
    /// <summary>Further silence after the keepalive PING before the connection is considered dead.</summary>
    internal static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(60);
    internal const string KeepalivePing = "PING :sexyirc-bouncer";

    private readonly BouncerNetwork _network;
    private readonly HistoryStore _history;
    private readonly BouncerState _state;
    private readonly TimeProvider _time;
    private readonly OwnEchoGuard _echoGuard;
    private readonly object _startLock = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile IrcClient? _client;
    private int _attempt;
    private long _lastLineTicks; // UTC ticks (TimeProvider clock) of the last line from upstream

    public UpstreamSession(BouncerNetwork network, HistoryStore history, BouncerState state, TimeProvider? time = null)
    {
        _network = network;
        _history = history;
        _state = state;
        _time = time ?? TimeProvider.System;
        _echoGuard = new OwnEchoGuard(_time);
    }

    public string NetworkName => _network.Name;

    /// <summary>The client of the current connection attempt; null between attempts and once stopped.</summary>
    public IrcClient? Client => _client;

    public bool IsRegistered => _client?.State == ConnectionState.Registered;

    /// <summary>
    /// Why the last connection attempt ended (the server's <c>ERROR</c> text, else the socket or TLS error);
    /// null before the first attempt ended or when no reason is known.
    /// </summary>
    public string? LastError => _lastError;
    private volatile string? _lastError;

    /// <summary>
    /// Every upstream line after RPL_WELCOME (001), already carrying a <c>time</c> tag and stored in history
    /// where applicable. Not raised for PING, CAP, AUTHENTICATE, registration lines before 001, or lines the
    /// history rejected as duplicates. Raised on the connection's read thread.
    /// </summary>
    public event Action<IrcMessage>? LineReceived;

    /// <summary>Runs the connect / reconnect loop until <paramref name="ct"/> is cancelled or the session is disposed.</summary>
    public Task StartAsync(CancellationToken ct)
    {
        lock (_startLock)
        {
            if (_loop is not null) throw new InvalidOperationException("Upstream session already started.");
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _loop = RunAsync(_cts.Token);
            return _loop;
        }
    }

    /// <summary>Sends a raw line upstream; ignored unless registered. Never written to history.</summary>
    public void SendFromClient(string rawLine)
    {
        var client = _client;
        if (client?.State == ConnectionState.Registered) client.Send(rawLine);
    }

    /// <summary>Wait before reconnect attempt number <paramref name="attempt"/> (0-based): 1, 2, 4, … seconds, capped at 300.</summary>
    internal TimeSpan NextBackoff(int attempt)
    {
        if (attempt < 0) attempt = 0;
        if (attempt >= 30) return MaxBackoff;
        var delay = TimeSpan.FromSeconds(1L << attempt);
        return delay < MaxBackoff ? delay : MaxBackoff;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            var options = _network.ToConnectionOptions(_state.EffectiveChannels(_network.Name, _network.Channels ?? []));
            var client = new IrcClient(options);
            _ownModeRequests.Clear();   // the previous attempt's read thread is done: its client was disposed
            _own329For = null;
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string? serverError = null;   // ERROR text of this attempt: more telling than "connection closed"
            client.StateChanged += (_, e) =>
            {
                if (e.State == ConnectionState.Registered)
                {
                    Volatile.Write(ref _attempt, 0);
                    _lastError = null;
                }
                else if (e.State is ConnectionState.Disconnected or ConnectionState.Failed)
                {
                    string? reason = Volatile.Read(ref serverError)
                                     ?? (string.IsNullOrWhiteSpace(e.Detail) ? null : e.Detail.Trim());
                    if (reason is not null) _lastError = reason;
                    ended.TrySetResult();
                }
            };
            client.RawMessage += (_, e) =>
            {
                Interlocked.Exchange(ref _lastLineTicks, _time.GetUtcNow().UtcTicks);
                if (e.Message.Command == "ERROR" && e.Message.GetParam(0) is { Length: > 0 } error)
                    Volatile.Write(ref serverError, error.Trim());
                OnUpstreamLine(client, e.Message);
            };
            _client = client;
            Interlocked.Exchange(ref _lastLineTicks, _time.GetUtcNow().UtcTicks);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task watchdog = Task.CompletedTask;

            try
            {
                await client.ConnectAsync(ct).ConfigureAwait(false);
                if (client.State != ConnectionState.Failed)
                    watchdog = WatchdogAsync(client, ended, attemptCts.Token);
                await ended.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally
            {
                await attemptCts.CancelAsync().ConfigureAwait(false);
                await watchdog.ConfigureAwait(false);
                _client = null;
                await client.DisposeAsync().ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) break;
            var delay = NextBackoff(Interlocked.Increment(ref _attempt) - 1);
            Console.Error.WriteLine($"sexyirc-bouncer: [{_network.Name}] disconnected ({_lastError ?? "no reason given"}), " +
                                    $"reconnecting in {(int)delay.TotalSeconds} s");
            try { await Task.Delay(delay, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    // Runs on the connection's read thread, before IrcClient applies the line to its own state
    // (so channel membership and our nick are still as they were before this line).
    private void OnUpstreamLine(IrcClient client, IrcMessage message)
    {
        if (client.State != ConnectionState.Registered) return; // registration burst, incl. 001 itself
        if (message.Command is "PING" or "CAP" or "AUTHENTICATE") return;
        // Welcome burst of a (re)connection: attached clients already had theirs from the bouncer.
        if (IsRegistrationBurst(message.Command)) return;
        // Our own lines to services may carry passwords (IDENTIFY, REGISTER, …): never store or relay them.
        // The echo of a private CTCP (the app's automatic replies, /ctcp) is not shared either.
        if (message.Command is "PRIVMSG" or "NOTICE" && message.SourceNick is { } self && IsSelf(client, self)
            && ((message.GetParam(0) is { } to && (IrcTargets.AnyServices(to)
                    || (message.GetParam(1) is { } echoed && _echoGuard.Consume(message.Command, to, echoed))))
                || (message.GetParam(1) is { } text && IsPrivateCtcp(text))))
            return;

        if (IsOwnModeReply(client, message)) return;

        var (stamped, stampedByBouncer) = EnsureTime(message);
        var targets = HistoryTargets(client, stamped);
        bool stored = targets.Count == 0;
        foreach (string target in targets)
            stored |= Append(target, stamped, stampedByBouncer);
        if (!stored) return; // every copy was a duplicate (e.g. history replayed by the server)

        RecordOwnMembership(client, stamped);
        RaiseLineReceived(stamped);
    }

    // Read thread only. Channels whose 324 answers the MODE the IrcClient sends after our own JOIN, and the
    // channel whose 329 may follow such a 324 (only as the very next line).
    private readonly HashSet<string> _ownModeRequests = new(StringComparer.OrdinalIgnoreCase);
    private string? _own329For;

    /// <summary>
    /// The 324/329 answering the bouncer's own MODE request: not relayed (clients get 324 in the attach burst
    /// or by asking). Replies arrive in request order, so the first 324 after our JOIN is ours.
    /// </summary>
    private bool IsOwnModeReply(IrcClient client, IrcMessage m)
    {
        string? channel = m.GetParam(1);
        string? own329 = _own329For;
        _own329For = null;
        switch (m.Command)
        {
            case "JOIN" when m.SourceNick is { } nick && IsSelf(client, nick) && m.GetParam(0) is { Length: > 0 } joined
                             && client.GetChannel(joined) is null:
                _ownModeRequests.Add(joined);   // the IrcClient asks for its modes when it applies this line
                return false;
            case "324" when channel is not null && _ownModeRequests.Remove(channel):
                _own329For = channel;
                return true;
            case "329" when channel is not null && string.Equals(channel, own329, StringComparison.OrdinalIgnoreCase):
                return true;
            default:
                return false;
        }
    }

    // Each subscriber is isolated: a throwing handler must not stop the others, nor escape into the
    // connection's read loop (which would drop upstream and skip IrcClient's own handling of the line).
    private void RaiseLineReceived(IrcMessage message)
    {
        if (LineReceived is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<IrcMessage>>())
        {
            try
            {
                handler(message);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"sexyirc-bouncer: [{_network.Name}] line handler failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Detects half-open connections: after <see cref="IdlePingAfter"/> without any upstream line sends a
    /// keepalive PING; if still nothing arrives within <see cref="PingTimeout"/>, ends the attempt so the
    /// reconnect loop disposes the client and connects again.
    /// </summary>
    private async Task WatchdogAsync(IrcClient client, TaskCompletionSource ended, CancellationToken ct)
    {
        bool pinged = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var idle = _time.GetUtcNow().UtcTicks - Interlocked.Read(ref _lastLineTicks);
                var silence = TimeSpan.FromTicks(Math.Max(0, idle));
                if (silence < IdlePingAfter) pinged = false;

                var limit = pinged ? IdlePingAfter + PingTimeout : IdlePingAfter;
                if (silence >= limit)
                {
                    if (pinged)
                    {
                        Console.Error.WriteLine($"sexyirc-bouncer: [{_network.Name}] no reply from server, reconnecting");
                        _lastError = "no reply from server (ping timeout)";
                        ended.TrySetResult();
                        return;
                    }
                    client.Send(KeepalivePing);
                    pinged = true;
                    continue;
                }
                await Task.Delay(limit - silence, _time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private List<string> HistoryTargets(IrcClient client, IrcMessage m)
    {
        string? first = m.GetParam(0);
        string? source = m.SourceNick;
        switch (m.Command)
        {
            case "PRIVMSG":
            case "NOTICE":
                if (string.IsNullOrEmpty(first) || source is null) return [];
                // A CTCP request (VERSION, PING, …) is relayed live but not replayed: a client attaching later
                // would answer it again. ACTION is chat and is kept.
                if (m.Command == "PRIVMSG" && m.GetParam(1) is { } text && IsPrivateCtcp(text)) return [];
                if (IsChannel(first)) return [first];
                // Private: the conversation is the other party. Notices from a server (no user@host) are not stored.
                if (IsServerSource(m)) return [];
                return [IsSelf(client, source) ? first : source];
            case "JOIN":
            case "PART":
            case "KICK":
            case "TOPIC":
                return string.IsNullOrEmpty(first) ? [] : [first];
            case "QUIT":
            case "NICK":
                if (source is null) return [];
                bool self = IsSelf(client, source);
                return client.Channels
                    .Where(c => self || c.TryGet(source, out _))
                    .Select(c => c.Name)
                    .ToList();
            default:
                return [];
        }
    }

    private bool Append(string target, IrcMessage m, bool stampedByBouncer)
    {
        try
        {
            return _history.Append(_network.Name, target, m, stampedByBouncer);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Losing a history line must not drop the upstream connection; still relay it live.
            Console.Error.WriteLine($"sexyirc-bouncer: [{_network.Name}] cannot write history for {target}: {e.Message}");
            return true;
        }
    }

    private void RecordOwnMembership(IrcClient client, IrcMessage m)
    {
        if (m.Command is not ("JOIN" or "PART")) return;
        string? channel = m.GetParam(0);
        if (string.IsNullOrEmpty(channel) || m.SourceNick is not { } source || !IsSelf(client, source)) return;

        if (m.Command == "JOIN") _state.RecordJoin(_network.Name, channel);
        else _state.RecordPart(_network.Name, channel);
        try
        {
            _state.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"sexyirc-bouncer: cannot save state: {e.Message}");
        }
    }

    /// <summary>The line with a <c>time</c> tag; StampedByBouncer is true when the server sent none and it was added here.</summary>
    private (IrcMessage Message, bool StampedByBouncer) EnsureTime(IrcMessage m)
    {
        if (m.Tags.TryGetValue("time", out string? t) && !string.IsNullOrEmpty(t)) return (m, false);
        var tags = new Dictionary<string, string?>(m.Tags)
        {
            ["time"] = _time.GetUtcNow().UtcDateTime.ToString(HistoryStore.TimeFormat, CultureInfo.InvariantCulture),
        };
        var stamped = new IrcMessage { Tags = tags, Prefix = m.Prefix, Command = m.Command, Parameters = m.Parameters };
        return (new IrcMessage
        {
            Tags = tags,
            Prefix = m.Prefix,
            Command = m.Command,
            Parameters = m.Parameters,
            Raw = IrcMessageFormatter.Format(stamped),
        }, true);
    }

    /// <summary>See <see cref="IrcTargets.IsServices"/>.</summary>
    internal static bool IsServicesTarget(string target) => IrcTargets.IsServices(target);

    /// <summary>
    /// A client sent a message to a list that includes services: the echo of each other target must not be
    /// stored nor relayed either. Call before sending.
    /// </summary>
    internal void ExpectPrivateEcho(string command, string targets, string text) =>
        _echoGuard.ExpectIfServices(command, targets, text);

    /// <summary>A CTCP request or reply other than ACTION: stays between the sending client and the upstream.</summary>
    internal static bool IsPrivateCtcp(string text) =>
        IrcCtcp.TryParse(text, out string command, out _) && command != "ACTION";

    /// <summary>RPL_WELCOME..RPL_ISUPPORT (001–005), LUSERS and connection counts (250–266), MOTD (372/375/376/422).</summary>
    private static bool IsRegistrationBurst(string command) =>
        command.Length == 3 && int.TryParse(command, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
        && n is (>= 1 and <= 5) or (>= 250 and <= 266) or 372 or 375 or 376 or 422;

    private static bool IsSelf(IrcClient client, string nick) =>
        string.Equals(nick, client.Nick, StringComparison.OrdinalIgnoreCase);

    private static bool IsServerSource(IrcMessage m) =>
        m.Prefix is { } p && !p.Contains('!') && !p.Contains('@') && p.Contains('.');

    private static bool IsChannel(string target) =>
        target[0] is '#' or '&' or '+' or '!';

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_startLock)
        {
            loop = _loop;
            _cts?.Cancel();
        }
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _cts?.Dispose();
    }
}
