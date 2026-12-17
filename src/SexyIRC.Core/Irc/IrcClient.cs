using System.Net;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace SexyIRC.Core.Irc;

/// <summary>
/// High-level IRC client: drives registration (IRCv3 CAP negotiation, optionally SASL PLAIN), answers PINGs,
/// tracks joined channels and their membership, and raises semantic events the UI binds to.
/// </summary>
public sealed class IrcClient : IAsyncDisposable
{
    private const char CtcpMarker = '';
    private const string LagTokenPrefix = "sexyirc-lag-";

    private readonly IrcConnectionOptions _options;
    private IrcConnection? _connection;
    // Test seam: when set, outbound lines go here instead of the socket.
    private readonly Action<string>? _sendSink;
    private readonly TimeProvider _time;

    // IRCv3 capability negotiation state.
    private readonly HashSet<string> _enabledCaps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _availableCaps = new(StringComparer.Ordinal);
    private bool _capNegotiating;
    // Open batches: reference id -> batch type (e.g. "chathistory").
    private readonly Dictionary<string, string> _openBatches = new(StringComparer.Ordinal);
    private readonly List<IrcMessage> _isupportLines = [];

    private readonly Dictionary<string, IrcChannel> _channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _pendingNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly IrcIsupport _isupport = new();
    // nick -> host from the last nick!user@host prefix seen; read from the UI thread, hence concurrent.
    private readonly ConcurrentDictionary<string, string> _hosts = new(StringComparer.OrdinalIgnoreCase);

    // Registration and liveness.
    private readonly object _timerLock = new();
    private ITimer? _registrationTimer;
    private volatile Exception? _abortError;
    private long _lastReceivedTicks;
    private bool _triedAltNick;
    private int _learnedNickLen;
    private bool _saslReported;

    public IrcClient(IrcConnectionOptions options) : this(options, TimeProvider.System) { }

    private IrcClient(IrcConnectionOptions options, TimeProvider time)
    {
        _options = options;
        _time = time;
        Nick = options.Nick;
    }

    /// <summary>
    /// Test constructor: lines passed to <see cref="Send"/> go to <paramref name="sendSink"/>, and
    /// <see cref="ConnectAsync"/> starts registration without opening a socket.
    /// </summary>
    internal IrcClient(IrcConnectionOptions options, Action<string> sendSink, TimeProvider? time = null)
        : this(options, time ?? TimeProvider.System)
    {
        _sendSink = sendSink;
    }

    public string Nick { get; private set; }
    public string ServerLabel => _options.DisplayName ?? _options.Host;
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public IReadOnlyCollection<IrcChannel> Channels => _channels.Values;
    public IrcChannel? GetChannel(string name) => _channels.GetValueOrDefault(name);

    /// <summary>IRCv3 capabilities the server acknowledged for this connection.</summary>
    public IReadOnlySet<string> EnabledCaps => _enabledCaps;
    /// <summary>RPL_ISUPPORT (005) lines received for this connection, in order.</summary>
    public IReadOnlyList<IrcMessage> IsupportLines => _isupportLines;
    /// <summary>Server name taken from the prefix of RPL_WELCOME (001).</summary>
    public string? ServerName { get; private set; }

    /// <summary>True between a 306 and the next 305; cleared on a new registration.</summary>
    public bool IsAway { get; private set; }

    /// <summary>Host last seen for <paramref name="nick"/> in a nick!user@host prefix, or null.</summary>
    public string? HostOf(string nick) => _hosts.GetValueOrDefault(nick);

    /// <summary>
    /// The nick the server said was taken (433) while registering on this connection; null when the first one was
    /// accepted. <see cref="Nick"/> is then the fallback (<see cref="IrcConnectionOptions.AltNick"/> or nick_).
    /// </summary>
    public string? RejectedNick { get; private set; }

    /// <summary>Text of the last ERROR line from the server on this connection (e.g. "Invalid credentials").</summary>
    public string? LastServerError { get; private set; }

    /// <summary>When the last line arrived from the server (or the registration began).</summary>
    public DateTimeOffset LastReceived => new(Interlocked.Read(ref _lastReceivedTicks), TimeSpan.Zero);

    /// <summary>Round trip of the last answered <see cref="SendLagPing"/>; null until one is answered on this connection.</summary>
    public TimeSpan? Lag { get; private set; }

    public event EventHandler<ConnectionStateEventArgs>? StateChanged;
    public event EventHandler<RawMessageEventArgs>? RawMessage;
    public event EventHandler<ChatMessageEventArgs>? ChatMessage;
    public event EventHandler<ChannelEventArgs>? Joined;
    public event EventHandler<PartEventArgs>? Parted;
    public event EventHandler<QuitEventArgs>? UserQuit;
    public event EventHandler<NickChangeEventArgs>? NickChanged;
    public event EventHandler<TopicEventArgs>? TopicChanged;
    public event EventHandler<UserListEventArgs>? UserListChanged;
    /// <summary>Raised on 366 with every name received in the 353 lines of that channel.</summary>
    public event EventHandler<NamesEventArgs>? NamesReceived;
    /// <summary>Raised for channel and user MODE lines and for the 324/221 replies.</summary>
    public event EventHandler<ModeEventArgs>? ModeChanged;
    public event EventHandler<KickEventArgs>? Kicked;
    public event EventHandler<InviteEventArgs>? Invited;
    /// <summary>Every CTCP except ACTION. The client never replies; replies are the app's job.</summary>
    public event EventHandler<CtcpEventArgs>? CtcpReceived;
    /// <summary>Numerics the client does not consume itself (250-266, 301, 311-319, 4xx/5xx, a 433 after 001...).</summary>
    public event EventHandler<NumericEventArgs>? NumericReply;
    /// <summary>305/306 for ourselves and AWAY lines (away-notify) for others.</summary>
    public event EventHandler<AwayEventArgs>? AwayChanged;
    public event EventHandler<ServerNoticeEventArgs>? ServerNotice;
    /// <summary>Something about the registration the user should know (SASL failed or not offered).</summary>
    public event EventHandler<IrcProblemEventArgs>? Problem;
    public event EventHandler? LagChanged;
    /// <summary>Raised after each 005 line has been applied to <see cref="Isupport"/>.</summary>
    public event EventHandler? IsupportChanged;
    /// <summary>End of the MOTD (376 or 422), once per registration: ISUPPORT has already arrived.</summary>
    public event EventHandler? Ready;

    public IrcIsupport Isupport => _isupport;
    public CaseMapping CaseMapping => _isupport.CaseMapping;

    /// <summary>Local address of the current connection (null without a socket, e.g. the test sink); for DCC.</summary>
    public IPAddress? LocalAddress => _connection?.LocalEndPoint?.Address is { IsIPv4MappedToIPv6: true } a ? a.MapToIPv4() : _connection?.LocalEndPoint?.Address;

    // ---- lifecycle -------------------------------------------------------

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        SetState(ConnectionState.Connecting);
        if (_sendSink is not null)
        {
            StartRegistration();
            return;
        }

        _connection = new IrcConnection(_options);
        _connection.MessageReceived += OnRawMessage;
        _connection.Disconnected += OnDisconnected;

        try
        {
            await _connection.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetState(ConnectionState.Failed, ex.Message, ex);
            return;
        }

        StartRegistration();
    }

    /// <summary>Resets per-connection state and sends the registration burst.</summary>
    internal void StartRegistration()
    {
        _enabledCaps.Clear();
        _availableCaps.Clear();
        _openBatches.Clear();
        _isupportLines.Clear();
        _isupport.Reset();
        _readyRaised = false;
        _hosts.Clear();
        IsAway = false;
        ServerName = null;
        SetLag(null);
        Nick = _options.Nick;
        RejectedNick = null;
        LastServerError = null;
        _triedAltNick = false;
        _learnedNickLen = 0;
        _saslReported = false;
        _abortError = null;
        Interlocked.Exchange(ref _lastReceivedTicks, _time.GetUtcNow().UtcTicks);
        SetState(ConnectionState.Registering);
        StartRegistrationTimer();
        Register();
    }

    private void StartRegistrationTimer()
    {
        var limit = _options.RegistrationTimeout;
        if (limit <= TimeSpan.Zero || limit == Timeout.InfiniteTimeSpan) return;
        lock (_timerLock)
        {
            _registrationTimer?.Dispose();
            ITimer? timer = null;
            timer = _time.CreateTimer(_ =>
            {
                lock (_timerLock)
                {
                    if (!ReferenceEquals(timer, _registrationTimer)) return;
                    _registrationTimer = null;
                }
                timer?.Dispose();
                if (State == ConnectionState.Registering)
                    Abort(new IrcRegistrationException(IrcRegistrationFailure.Timeout,
                        $"No welcome from the server within {limit.TotalSeconds:0} s."));
            }, null, limit, Timeout.InfiniteTimeSpan);
            _registrationTimer = timer;
        }
    }

    private void StopRegistrationTimer()
    {
        lock (_timerLock)
        {
            _registrationTimer?.Dispose();
            _registrationTimer = null;
        }
    }

    /// <summary>
    /// Ends this connection as a drop: <see cref="StateChanged"/> reports Disconnected with <paramref name="error"/>
    /// (its message as the detail), as when the socket closes. For a dead connection or a registration that cannot go on.
    /// </summary>
    public void Abort(Exception error)
    {
        if (State is ConnectionState.Disconnected or ConnectionState.Failed) return;
        _abortError = error;
        StopRegistrationTimer();
        if (_connection is { } conn)
            _ = Task.Run(conn.DisconnectAsync);         // its read loop ends: OnDisconnected reports the error
        else
            OnDisconnected(this, error.Message);
    }

    private bool UseSasl => !string.IsNullOrEmpty(_options.SaslAccount) && _options.SaslPassword is not null;

    private void Register()
    {
        _capNegotiating = true;
        Send("CAP LS 302");

        if (!string.IsNullOrEmpty(_options.ServerPassword))
            Send($"PASS {_options.ServerPassword}");

        Send($"NICK {_options.Nick}");
        Send($"USER {_options.User} 0 * :{_options.RealName}");
    }

    private void OnDisconnected(object? sender, string? reason)
    {
        StopRegistrationTimer();
        if (State is ConnectionState.Disconnected or ConnectionState.Failed) return;
        var error = _abortError ?? _connection?.Error;
        SetState(ConnectionState.Disconnected, _abortError?.Message ?? reason, error);
    }

    /// <summary>Test seam: behaves as if the socket closed with <paramref name="reason"/>.</summary>
    internal void SimulateDisconnect(string? reason) => OnDisconnected(this, reason);

    // ---- outbound commands ----------------------------------------------

    /// <summary>Sends one IRC line; anything from the first CR, LF or NUL on is dropped so a pasted text cannot inject a second line.</summary>
    public void Send(string rawLine)
    {
        int cut = rawLine.AsSpan().IndexOfAny('\r', '\n', '\0');
        if (cut >= 0) rawLine = rawLine[..cut];
        if (rawLine.Length == 0) return;
        if (_sendSink is not null) _sendSink(rawLine);
        else _connection?.Send(rawLine);
    }

    public void Join(string channel) => Send($"JOIN {channel}");

    public void Part(string channel, string? reason = null) =>
        Send(reason is null ? $"PART {channel}" : $"PART {channel} :{reason}");

    public void SendMessage(string target, string text)
    {
        Send($"PRIVMSG {target} :{text}");
        // Echo locally so the user sees their own line, unless the server echoes it (echo-message).
        if (!_enabledCaps.Contains("echo-message"))
            ChatMessage?.Invoke(this, new ChatMessageEventArgs(
                ScopeFor(target), target, Nick, text, isAction: false, isNotice: false, isSelf: true, time: _time.GetUtcNow()));
    }

    public void SendAction(string target, string text)
    {
        Send($"PRIVMSG {target} :{CtcpMarker}ACTION {text}{CtcpMarker}");
        if (!_enabledCaps.Contains("echo-message"))
            ChatMessage?.Invoke(this, new ChatMessageEventArgs(
                ScopeFor(target), target, Nick, text, isAction: true, isNotice: false, isSelf: true, time: _time.GetUtcNow()));
    }

    public void SendNotice(string target, string text)
    {
        Send($"NOTICE {target} :{text}");
        if (!_enabledCaps.Contains("echo-message"))
            ChatMessage?.Invoke(this, new ChatMessageEventArgs(
                ScopeFor(target), target, Nick, text, isAction: false, isNotice: true, isSelf: true, time: _time.GetUtcNow()));
    }

    /// <summary>Sends a CTCP request as a PRIVMSG, without a local echo.</summary>
    public void SendCtcp(string target, string command, string? args) =>
        Send($"PRIVMSG {target} :{IrcCtcp.Format(command, args)}");

    /// <summary>Sends a CTCP reply as a NOTICE, without a local echo.</summary>
    public void SendCtcpReply(string target, string command, string? args) =>
        Send($"NOTICE {target} :{IrcCtcp.Format(command, args)}");

    public void ChangeNick(string newNick) => Send($"NICK {newNick}");

    /// <summary>Sends <c>PING :sexyirc-lag-&lt;ticks&gt;</c>; the matching PONG sets <see cref="Lag"/>.</summary>
    public void SendLagPing() => Send($"PING :{LagTokenPrefix}{_time.GetUtcNow().UtcTicks.ToString(CultureInfo.InvariantCulture)}");

    public void Quit(string? reason = null) =>
        Send(reason is null ? "QUIT" : $"QUIT :{reason}");

    private MessageScope ScopeFor(string target) =>
        IsChannel(target) ? MessageScope.Channel : MessageScope.Private;

    private static bool IsChannel(string target) =>
        target.Length > 0 && (target[0] == '#' || target[0] == '&' || target[0] == '+' || target[0] == '!');

    // ---- inbound dispatch ------------------------------------------------

    /// <summary>Test seam: processes <paramref name="rawLine"/> as if it came from the socket.</summary>
    internal void Receive(string rawLine) =>
        OnRawMessage(this, new RawMessageEventArgs(IrcMessageParser.Parse(rawLine)));

    private void OnRawMessage(object? sender, RawMessageEventArgs e)
    {
        var m = e.Message;
        Interlocked.Exchange(ref _lastReceivedTicks, _time.GetUtcNow().UtcTicks);
        RawMessage?.Invoke(this, e);
        TrackHost(m);

        switch (m.Command)
        {
            case "PING":
                Send($"PONG :{m.GetParam(0)}");
                break;
            case "PONG": HandlePong(m); break;
            case "PRIVMSG": HandlePrivmsg(m, isNotice: false); break;
            case "NOTICE": HandlePrivmsg(m, isNotice: true); break;
            case "JOIN": HandleJoin(m); break;
            case "PART": HandlePart(m); break;
            case "QUIT": HandleQuit(m); break;
            case "NICK": HandleNick(m); break;
            case "TOPIC": HandleTopic(m); break;
            case "MODE": HandleMode(m); break;
            case "KICK": HandleKick(m); break;
            case "INVITE": HandleInvite(m); break;
            case "AWAY": HandleAway(m); break;
            case "CAP": HandleCap(m); break;
            case "BATCH": HandleBatch(m); break;
            case "AUTHENTICATE": HandleAuthenticate(m); break;
            case "ERROR":
                LastServerError = m.GetParam(0) ?? "ERROR";
                ServerNotice?.Invoke(this, new ServerNoticeEventArgs(LastServerError));
                break;
            default:
                if (m.IsNumeric) HandleNumeric(m);
                break;
        }
    }

    private void HandleNumeric(IrcMessage m)
    {
        switch (m.Command)
        {
            case "001": // RPL_WELCOME
                _capNegotiating = false;
                ServerName = m.Prefix;
                // The welcome's target is our nick as the server knows it (it may differ from the one we
                // asked for, e.g. through ZNC or soju when the upstream nick is different).
                if (m.GetParam(0) is { Length: > 0 } me && me != "*") Nick = me;
                StopRegistrationTimer();
                if (UseSasl && !_saslReported && !_enabledCaps.Contains("sasl"))
                    ReportProblem(IrcProblem.SaslNotOffered, null, null);
                if (m.Parameters.Count > 1 && m.Parameters[^1] is { Length: > 0 } welcome)
                    ServerNotice?.Invoke(this, new ServerNoticeEventArgs(welcome));
                // Autojoin before the state change, so it goes out ahead of what the app sends on Registered.
                foreach (string line in IrcJoin.Lines(IrcJoin.ParseAll(_options.AutoJoinChannels))) Send(line);
                SetState(ConnectionState.Registered);
                break;
            case "005": // ISUPPORT
                _isupportLines.Add(m);
                _isupport.Apply(m.Parameters);
                IsupportChanged?.Invoke(this, EventArgs.Empty);
                break;
            case "324": // RPL_CHANNELMODEIS: <me> <channel> <modes> [args...]
                {
                    string channel = m.GetParam(1) ?? "";
                    var changes = IrcModes.ParseChannel(m.Parameters.Skip(2).ToList(), _isupport);
                    _channels.GetValueOrDefault(channel)?.ReplaceModes(changes, _isupport);
                    ModeChanged?.Invoke(this, new ModeEventArgs(channel, null, changes, true, true));
                }
                break;
            case "221": // RPL_UMODEIS: <me> <modes>
                ModeChanged?.Invoke(this, new ModeEventArgs(
                    m.GetParam(0) ?? Nick, null, IrcModes.ParseUser(m.GetParam(1) ?? ""), false, true));
                break;
            case "332": // RPL_TOPIC: <me> <channel> :topic
                {
                    string channel = m.GetParam(1) ?? "";
                    string topic = m.GetParam(2) ?? "";
                    if (_channels.TryGetValue(channel, out var c)) c.Topic = topic;
                    TopicChanged?.Invoke(this, new TopicEventArgs(channel, topic));
                }
                break;
            case "353": // RPL_NAMREPLY: <me> <symbol> <channel> :names
                HandleNames(m);
                break;
            case "366": // RPL_ENDOFNAMES
                {
                    string channel = m.GetParam(1) ?? "";
                    if (_pendingNames.Remove(channel, out var names))
                        NamesReceived?.Invoke(this, new NamesEventArgs(channel, names));
                    UserListChanged?.Invoke(this, new UserListEventArgs(channel));
                }
                break;
            case "305": case "306": // RPL_UNAWAY / RPL_NOWAWAY
                IsAway = m.Command == "306";
                AwayChanged?.Invoke(this, new AwayEventArgs(Nick, IsAway, null, true));
                break;
            case "329": case "333": // channel creation time / topic setter: not shown
                break;
            case "433" when State != ConnectionState.Registered: // ERR_NICKNAMEINUSE during registration: the alternative, else nick_
                {
                    string taken = m.GetParam(1) is { Length: > 0 } t ? t : Nick;
                    RejectedNick ??= taken;
                    // A server that cuts long nicks answers with the cut one: that is its NICKLEN.
                    if (taken.Length < Nick.Length && Nick.StartsWith(taken, StringComparison.OrdinalIgnoreCase))
                        _learnedNickLen = taken.Length;
                    Nick = NextNick();
                }
                Send($"NICK {Nick}");
                break;
            case "432" when State != ConnectionState.Registered: // ERR_ERRONEUSNICKNAME during registration: retrying cannot fix it
                Abort(new IrcRegistrationException(IrcRegistrationFailure.ErroneousNick,
                    m.Parameters.Count > 2 ? m.Parameters[^1] : "Erroneous nickname", m.GetParam(1) ?? Nick));
                break;
            case "004": // RPL_MYINFO: server name, version and mode letters, nothing a person reads
                break;
            case "375": case "372": case "376": // MOTD start/line/end
            case "002": case "003":
                ServerNotice?.Invoke(this, new ServerNoticeEventArgs(m.Parameters.Count > 0 ? m.Parameters[^1] : ""));
                if (m.Command == "376") RaiseReady();
                break;
            case "422": // ERR_NOMOTD: also the end of registration; still shown as a numeric
                RaiseReady();
                NumericReply?.Invoke(this, new NumericEventArgs(m));
                break;
            case "903": // SASL success
                EndCapNegotiation();
                break;
            case "902": case "904": case "905": case "906": case "907": // SASL failure
                ReportProblem(IrcProblem.SaslFailed, int.Parse(m.Command, CultureInfo.InvariantCulture),
                    m.Parameters.Count > 1 ? m.Parameters[^1] : null);
                EndCapNegotiation();
                break;
            default:
                NumericReply?.Invoke(this, new NumericEventArgs(m));
                break;
        }
    }

    private bool _readyRaised;

    private void ReportProblem(IrcProblem kind, int? code, string? text)
    {
        _saslReported = true;
        Problem?.Invoke(this, new IrcProblemEventArgs(kind, code, text));
    }

    // The nick after a 433: the alternative once, then "_" appended (within NICKLEN when the server told it).
    private string NextNick()
    {
        if (!_triedAltNick && _options.AltNick?.Trim() is { Length: > 0 } alt
            && !string.Equals(alt, Nick, StringComparison.OrdinalIgnoreCase))
        {
            _triedAltNick = true;
            return alt;
        }
        _triedAltNick = true;
        int max = _isupport.NickLength > 0 ? _isupport.NickLength : _learnedNickLen;
        string next = Nick + "_";
        if (max <= 0 || next.Length <= max) return next;
        // At the limit: the last characters become "_", "1", "2"… (so the nick still changes).
        string stem = Nick[..Math.Min(Nick.Length, max - 1)];
        if (stem + "_" != Nick) return stem + "_";
        for (int i = 1; i < 10; i++)
        {
            string candidate = stem + i.ToString(CultureInfo.InvariantCulture);
            if (candidate != Nick) return candidate;
        }
        return stem + "_";
    }

    private void RaiseReady()
    {
        if (_readyRaised) return;
        _readyRaised = true;
        Ready?.Invoke(this, EventArgs.Empty);
    }

    private void HandleCap(IrcMessage m)
    {
        // :server CAP <target> <subcommand> [*] :<caps>
        string sub = m.GetParam(1) ?? "";
        string caps = m.Parameters.Count > 2 ? m.Parameters[^1] : "";
        // CAP LS 302 continuation: "CAP * LS * :caps" means more lines follow.
        bool more = m.Parameters.Count > 3 && m.GetParam(2) == "*";

        switch (sub)
        {
            case "LS":
                foreach (string cap in SplitCaps(caps))
                    _availableCaps.Add(CapName(cap));
                if (!more && _capNegotiating)
                {
                    if (UseSasl && !_availableCaps.Contains("sasl") && !_saslReported)
                        ReportProblem(IrcProblem.SaslNotOffered, null, null);
                    RequestCaps();
                }
                break;
            case "ACK":
                bool saslAcked = false;
                foreach (string cap in SplitCaps(caps))
                {
                    if (cap.StartsWith('-')) { _enabledCaps.Remove(cap[1..]); continue; }
                    string name = CapName(cap);
                    _enabledCaps.Add(name);
                    if (name == "sasl") saslAcked = true;
                }
                if (saslAcked && UseSasl)
                    Send("AUTHENTICATE PLAIN");
                else
                    EndCapNegotiation();
                break;
            case "NAK":
                EndCapNegotiation();
                break;
            case "NEW":
                foreach (string cap in SplitCaps(caps))
                    _availableCaps.Add(CapName(cap));
                break;
            case "DEL":
                foreach (string cap in SplitCaps(caps))
                {
                    _availableCaps.Remove(CapName(cap));
                    _enabledCaps.Remove(CapName(cap));
                }
                break;
        }
    }

    private void RequestCaps()
    {
        var wanted = _options.RequestedCaps.Where(_availableCaps.Contains).ToList();
        if (UseSasl && _availableCaps.Contains("sasl") && !wanted.Contains("sasl"))
            wanted.Add("sasl");

        if (wanted.Count > 0)
            Send($"CAP REQ :{string.Join(' ', wanted)}");
        else
            EndCapNegotiation();
    }

    private void EndCapNegotiation()
    {
        if (!_capNegotiating) return;
        _capNegotiating = false;
        Send("CAP END");
    }

    private static string[] SplitCaps(string caps) =>
        caps.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // "sasl=PLAIN,EXTERNAL" -> "sasl"
    private static string CapName(string cap)
    {
        int eq = cap.IndexOf('=');
        return eq >= 0 ? cap[..eq] : cap;
    }

    private void HandleBatch(IrcMessage m)
    {
        // BATCH +<id> <type> [params...]  /  BATCH -<id>
        string reference = m.GetParam(0) ?? "";
        if (reference.Length < 2) return;
        if (reference[0] == '+')
            _openBatches[reference[1..]] = m.GetParam(1) ?? "";
        else if (reference[0] == '-')
            _openBatches.Remove(reference[1..]);
    }

    private bool IsInChathistoryBatch(IrcMessage m) =>
        m.Tags.TryGetValue("batch", out string? id) && id is not null
        && _openBatches.TryGetValue(id, out string? type) && type == "chathistory";

    private static DateTimeOffset? ServerTime(IrcMessage m) =>
        m.Tags.TryGetValue("time", out string? value)
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : null;

    private void HandleAuthenticate(IrcMessage m)
    {
        if (m.GetParam(0) == "+")
        {
            string payload = $"{_options.SaslAccount}\0{_options.SaslAccount}\0{_options.SaslPassword}";
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
            Send($"AUTHENTICATE {b64}");
        }
    }

    private void HandlePong(IrcMessage m)
    {
        // Servers differ on where the token goes ("PONG :t", "PONG server :t").
        foreach (string p in m.Parameters)
        {
            if (!p.StartsWith(LagTokenPrefix, StringComparison.Ordinal)) continue;
            if (!long.TryParse(p.AsSpan(LagTokenPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
                continue;
            var lag = _time.GetUtcNow() - new DateTimeOffset(ticks, TimeSpan.Zero);
            if (lag >= TimeSpan.Zero) SetLag(lag);
            return;
        }
    }

    private void SetLag(TimeSpan? lag)
    {
        if (Lag == lag) return;
        Lag = lag;
        LagChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HandlePrivmsg(IrcMessage m, bool isNotice)
    {
        string sender = m.SourceNick ?? "?";
        string target = m.GetParam(0) ?? "";
        string text = m.GetParam(1) ?? "";

        bool isAction = false;
        bool isSelfSender = string.Equals(sender, Nick, StringComparison.OrdinalIgnoreCase);
        if (IrcCtcp.TryParse(text, out string ctcpCommand, out string ctcpArgs))
        {
            if (ctcpCommand == "ACTION")
            {
                isAction = true;
                text = ctcpArgs;
            }
            else
            {
                CtcpReceived?.Invoke(this, new CtcpEventArgs(
                    sender, m.Prefix, target, ctcpCommand, ctcpArgs, isNotice, isSelfSender, IsInChathistoryBatch(m)));
                return;
            }
        }

        bool toChannel = IsChannel(target);
        bool isSelf = isSelfSender;
        MessageScope scope = toChannel ? MessageScope.Channel : MessageScope.Private;
        // For a private message the conversation key is the other party: the sender, or the
        // recipient when it is our own line (echo-message, or sent from another client of the same account).
        string convo = toChannel || isSelf ? target : sender;
        m.Tags.TryGetValue("msgid", out string? msgId);
        ChatMessage?.Invoke(this, new ChatMessageEventArgs(
            scope, convo, sender, text, isAction, isNotice,
            ServerTime(m) ?? _time.GetUtcNow(), msgId, IsInChathistoryBatch(m), isSelf, m.Prefix));
    }

    private void HandleJoin(IrcMessage m)
    {
        // extended-join: JOIN <channel> <account> :<realname>; the channel is always the first parameter.
        string channel = m.GetParam(0) ?? "";
        string nick = m.SourceNick ?? "";

        if (string.Equals(nick, Nick, StringComparison.OrdinalIgnoreCase))
        {
            // Already in it (e.g. the server attached us to an always-on session before our autojoin).
            if (_channels.ContainsKey(channel)) return;
            _channels[channel] = new IrcChannel { Name = channel };
            Send($"MODE {channel}");
        }
        _channels.GetValueOrDefault(channel)?.AddOrUpdate(nick, "");
        Joined?.Invoke(this, new ChannelEventArgs(channel, nick));
    }

    private void HandleMode(IrcMessage m)
    {
        string target = m.GetParam(0) ?? "";
        if (target.Length == 0) return;
        if (!IsChannel(target))
        {
            ModeChanged?.Invoke(this, new ModeEventArgs(
                target, m.SourceNick, IrcModes.ParseUser(m.GetParam(1) ?? ""), false, false));
            return;
        }
        var changes = IrcModes.ParseChannel(m.Parameters.Skip(1).ToList(), _isupport);
        if (_channels.TryGetValue(target, out var channel))
        {
            foreach (var change in changes)
            {
                char prefix = _isupport.PrefixForMode(change.Mode);
                if (prefix != '\0' && change.Argument is not null)
                    channel.SetPrefix(change.Argument, prefix, change.Adding, _isupport);
                else
                    channel.ApplyMode(change, _isupport);
            }
        }
        ModeChanged?.Invoke(this, new ModeEventArgs(target, m.SourceNick, changes, true, false));
    }

    private void HandleKick(IrcMessage m)
    {
        // :kicker KICK <channel> <nick> [:reason]
        string channel = m.GetParam(0) ?? "";
        string nick = m.GetParam(1) ?? "";
        string? reason = m.Parameters.Count > 2 ? m.Parameters[^1] : null;
        if (string.Equals(nick, Nick, StringComparison.OrdinalIgnoreCase))
            _channels.Remove(channel);
        else
            _channels.GetValueOrDefault(channel)?.Remove(nick);
        Kicked?.Invoke(this, new KickEventArgs(channel, m.SourceNick ?? "", nick, reason));
    }

    private void HandleInvite(IrcMessage m)
    {
        // :inviter INVITE <nick> <channel>
        Invited?.Invoke(this, new InviteEventArgs(
            m.SourceNick ?? "", m.Prefix is not null && m.Prefix.Contains('!') ? m.Prefix : null,
            m.GetParam(0) ?? "", m.GetParam(1) ?? ""));
    }

    private void HandleAway(IrcMessage m)
    {
        // away-notify: ":nick!u@h AWAY :message" or ":nick!u@h AWAY" when they come back.
        string nick = m.SourceNick ?? "";
        string? message = m.Parameters.Count > 0 ? m.Parameters[^1] : null;
        bool away = !string.IsNullOrEmpty(message);
        foreach (var ch in _channels.Values)
            if (ch.TryGet(nick, out var user)) user.IsAway = away;
        AwayChanged?.Invoke(this, new AwayEventArgs(nick, away, away ? message : null, false));
    }

    private void TrackHost(IrcMessage m)
    {
        if (m.Prefix is not { } prefix) return;
        int bang = prefix.IndexOf('!');
        int at = prefix.IndexOf('@');
        if (bang > 0 && at > bang && at < prefix.Length - 1)
            _hosts[prefix[..bang]] = prefix[(at + 1)..];
    }

    private void HandlePart(IrcMessage m)
    {
        string channel = m.GetParam(0) ?? "";
        string nick = m.SourceNick ?? "";
        string? reason = m.Parameters.Count > 1 ? m.Parameters[^1] : null;

        if (string.Equals(nick, Nick, StringComparison.OrdinalIgnoreCase))
            _channels.Remove(channel);
        else
            _channels.GetValueOrDefault(channel)?.Remove(nick);

        Parted?.Invoke(this, new PartEventArgs(channel, nick, reason));
    }

    private void HandleQuit(IrcMessage m)
    {
        string nick = m.SourceNick ?? "";
        string? reason = m.GetParam(0);
        var channels = _channels.Values.Where(ch => ch.Remove(nick)).Select(ch => ch.Name).ToList();
        _hosts.TryRemove(nick, out _);
        UserQuit?.Invoke(this, new QuitEventArgs(nick, reason, channels));
    }

    private void HandleNick(IrcMessage m)
    {
        string oldNick = m.SourceNick ?? "";
        string newNick = m.GetParam(0) ?? "";
        if (string.Equals(oldNick, Nick, StringComparison.OrdinalIgnoreCase))
            Nick = newNick;
        foreach (var ch in _channels.Values) ch.Rename(oldNick, newNick);
        if (_hosts.TryRemove(oldNick, out string? host)) _hosts[newNick] = host;
        NickChanged?.Invoke(this, new NickChangeEventArgs(oldNick, newNick));
    }

    private void HandleTopic(IrcMessage m)
    {
        string channel = m.GetParam(0) ?? "";
        string topic = m.GetParam(1) ?? "";
        if (_channels.TryGetValue(channel, out var c)) c.Topic = topic;
        TopicChanged?.Invoke(this, new TopicEventArgs(channel, topic));
    }

    private void HandleNames(IrcMessage m)
    {
        string channel = m.GetParam(2) ?? "";
        string names = m.Parameters.Count > 0 ? m.Parameters[^1] : "";
        if (!_pendingNames.TryGetValue(channel, out var pending))
            _pendingNames[channel] = pending = [];
        _channels.TryGetValue(channel, out var c);
        foreach (string raw in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            pending.Add(raw);
            if (c is null) continue;
            // multi-prefix: every leading prefix character is kept ("@+bob").
            int n = 0;
            while (n < raw.Length && _isupport.IsPrefixChar(raw[n])) n++;
            string nick = raw[n..];
            if (nick.Length > 0) c.AddOrUpdate(nick, _isupport.OrderPrefixes(raw[..n]));
        }
    }

    private void SetState(ConnectionState state, string? detail = null, Exception? error = null)
    {
        State = state;
        StateChanged?.Invoke(this, new ConnectionStateEventArgs(state, detail, error));
    }

    public async ValueTask DisposeAsync()
    {
        StopRegistrationTimer();
        if (_connection is not null)
            await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
