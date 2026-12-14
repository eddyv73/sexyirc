using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using SexyIRC.App.Model.Dcc;
using SexyIRC.App.Model.Scripts;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

public enum SessionState { Disconnected, Connecting, Connected, Failed }

/// <summary>
/// One network: its <see cref="IrcClient"/> (a new one per connection attempt) and its buffers. IRC events are
/// routed into buffers through the <c>uiPost</c> callback; the public members are meant for the UI thread.
/// When a network marked <see cref="NetworkEntry.AutoConnect"/> drops without <see cref="DisconnectAsync"/>,
/// it reconnects after 1 s, doubling up to 60 s.
/// </summary>
public sealed partial class NetworkSession : INotifyPropertyChanged
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LocalBouncerStartTimeout = TimeSpan.FromSeconds(5);

    private readonly NetworkConfig _config;

    /// <summary>The local chat log; set by <see cref="SessionManager"/>, null when it has none.</summary>
    internal ChatLog? Log { get; set; }
    private readonly Func<IrcConnectionOptions, IrcClient> _clientFactory;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _time;
    private readonly OwnEchoGuard _echoGuard;
    private readonly CtcpResponder _ctcp;
    private readonly Action<NetworkConfig> _save;
    private readonly HashSet<string> _namesRequested = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Buffer> _byName = new(StringComparer.OrdinalIgnoreCase);

    // UI thread only.
    private IrcClient? _client;
    private IrcConnectionOptions? _options;
    private bool _wantConnected;
    // Bumped by every connection attempt and by DisconnectAsync: an attempt that awaited past a newer one gives up.
    private int _generation;
    private bool _starting;
    // Member lists, snapshotted on the IRC thread (the client's own collections belong to that thread).
    private readonly Dictionary<Buffer, IReadOnlyList<IrcUser>> _users = new(ReferenceEqualityComparer.Instance);
    private ITimer? _retryTimer;
    private TimeSpan _retryDelay = FirstRetryDelay;
    private int _retryAttempt;

    private SessionState _state;
    private string? _stateDetail;
    private string _nick;
    private TimeSpan? _lag;

    /// <summary>Highlight words, read on the IRC thread; <see cref="SessionManager"/> replaces the array when they change.</summary>
    internal volatile string[] HighlightSnapshot;

    public NetworkSession(NetworkEntry entry, NetworkConfig config, Func<IrcConnectionOptions, IrcClient> clientFactory,
        Action<Action> uiPost, TimeProvider? time = null, Action<NetworkConfig>? save = null, DccOptions? dcc = null)
    {
        _entry = entry;
        _config = config;
        _clientFactory = clientFactory;
        _uiPost = uiPost;
        _time = time ?? TimeProvider.System;
        _echoGuard = new OwnEchoGuard(_time);
        _ctcp = new CtcpResponder(_time, AppInfo.CtcpVersion);
        _save = save ?? (c => c.Save());
        _dcc = dcc ?? DccOptions.Default;
        _nick = ConnectNick;
        _ignoreSnapshot = [.. entry.Ignores];
        HighlightSnapshot = [.. config.Highlights];
        ServerBuffer = new Buffer(entry.Name, entry.Name, BufferKind.Server);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The member list of a channel buffer may have changed (raised on the UI thread).</summary>
    public event EventHandler<Buffer>? UsersChanged;

    /// <summary>The server refused (or forwarded, 470) our JOIN of the channel given; raised on the UI thread.</summary>
    public event EventHandler<string>? JoinRefused;

    // ERR_LINKCHANNEL (forward), NOSUCHCHANNEL, TOOMANYCHANNELS, CHANNELISFULL, INVITEONLYCHAN, BANNEDFROMCHAN,
    // BADCHANNELKEY, NEEDREGGEDNICK: "<me> <channel> ...".
    private static readonly int[] JoinRefusals = [470, 403, 405, 471, 473, 474, 475, 477];

    private NetworkEntry _entry;

    public NetworkEntry Entry => _entry;

    /// <summary>Whether its entry is in <see cref="NetworkConfig.Networks"/>; a <c>/connect</c> network is not until "guardar red".</summary>
    public bool IsSaved => _config.Networks.Any(n => ReferenceEquals(n, _entry));
    public SessionState State { get => _state; private set => Set(ref _state, value); }
    public string? StateDetail { get => _stateDetail; private set => Set(ref _stateDetail, value); }
    public Buffer ServerBuffer { get; }

    /// <summary>Channels and queries, in the order they were opened.</summary>
    public ObservableCollection<Buffer> Buffers { get; } = [];

    public string Nick { get => _nick; private set => Set(ref _nick, value); }

    /// <summary>We are marked away (305/306); false whenever the connection is down.</summary>
    public bool IsAway { get => _isAway; private set => Set(ref _isAway, value); }
    private bool _isAway;

    public TimeSpan? Lag { get => _lag; private set => Set(ref _lag, value); }

    /// <summary>A reconnect is scheduled (the network dropped and is marked <see cref="NetworkEntry.AutoConnect"/>).</summary>
    public bool RetryPending => _retryTimer is not null;

    /// <summary>
    /// True when the UI offers "Desconectar" for this network (tree menu, palette, /quit): it is up, or it will try
    /// again by itself (marked to connect at start, or a reconnect is scheduled) — so a network that keeps failing
    /// can always be stopped.
    /// </summary>
    public bool OffersDisconnect => ComputeOffersDisconnect(State, Entry.AutoConnect, RetryPending);

    internal static bool ComputeOffersDisconnect(SessionState state, bool autoConnect, bool retryPending) =>
        state is SessionState.Connected or SessionState.Connecting || autoConnect || retryPending;

    /// <summary>"directo", "bnc local" or "bnc &lt;host&gt;".</summary>
    public string Via => UsesLocalBouncer ? "bnc local" : Entry.ViaBouncer ? $"bnc {Entry.BouncerHost}" : UsesProxy ? "directo · socks5" : "directo";

    /// <summary>This network connects through its SOCKS5 proxy: direct (not local or remote bouncer), UseProxy and a host.</summary>
    public bool UsesProxy => !UsesLocalBouncer && !Entry.ViaBouncer && Entry.UseProxy && Entry.ProxyHost.Trim().Length > 0;

    // DCC stays off when the settings say proxy or the live connection went through one (settings edited since).
    private bool DccBehindProxy => UsesProxy || _options?.Proxy is not null;

    /// <summary>The next connection uses the shared <see cref="NetworkConfig.Nick"/> (no own nick, or through a bouncer).</summary>
    public bool UsesSharedNick => UsesLocalBouncer || Entry.ViaBouncer || Entry.Nick.Trim().Length == 0;

    // The nick the next connection asks for (a per-network nick only applies to direct connections).
    private string ConnectNick => UsesLocalBouncer ? _config.Nick : Entry.EffectiveNick(_config);

    private bool UsesLocalBouncer => LocalBouncerManager.IsSupported && _config.LocalBouncer.Enabled && Entry.UseLocalBouncer;

    /// <summary>
    /// Members of a channel buffer of this network, ops first, then voiced, then by nick: the snapshot taken with the
    /// last membership event that reached the UI thread (it does not read the client).
    /// </summary>
    public IReadOnlyList<IrcUser> UsersOf(Buffer b) => _users.GetValueOrDefault(b) ?? [];

    /// <summary>Runs on the IRC thread: a sorted copy of the channel's members (copies, since the client renames them).</summary>
    private static IReadOnlyList<IrcUser> SnapshotUsers(IrcClient c, string channel) =>
        c.GetChannel(channel) is not { } ch
            ? []
            : ch.Users
                .Select(u => new IrcUser { Nick = u.Nick, Prefixes = u.Prefixes, IsAway = u.IsAway })
                .OrderBy(u => c.Isupport.Rank(u.Prefix))
                .ThenBy(u => u.Nick, StringComparer.OrdinalIgnoreCase)
                .ToList();

    private void SetUsers(Buffer b, IReadOnlyList<IrcUser> users)
    {
        if (b.Kind != BufferKind.Channel) return;
        _users[b] = users;
        UsersChanged?.Invoke(this, b);
    }

    private void ClearUsers()
    {
        var had = _users.Keys.ToList();
        _users.Clear();
        foreach (var b in had) UsersChanged?.Invoke(this, b);
    }

    // Without a connection no channel is joined; the rejoin (or the bouncer's burst) JOIN marks them again.
    private void LeaveChannels()
    {
        foreach (var b in Buffers.Where(b => b.Kind == BufferKind.Channel))
        {
            b.IsJoined = false;
            b.Modes = null;
        }
    }

    // ---- connection -----------------------------------------------------

    /// <summary>Connects (a new client); does nothing while a connection is up or being set up.</summary>
    public async Task ConnectAsync()
    {
        _wantConnected = true;
        if (_starting || _client is { State: not (ConnectionState.Disconnected or ConnectionState.Failed) }) return;
        CancelRetry();
        _retryDelay = FirstRetryDelay;
        _retryAttempt = 0;
        await StartClientAsync();
    }

    public async Task DisconnectAsync(string? reason = null)
    {
        _wantConnected = false;
        _generation++;                                 // an attempt still resolving its options gives up
        _starting = false;
        CancelRetry();
        try { _client?.Quit(reason ?? "Leaving"); }
        catch (Exception ex) { CrashLog.Write("NetworkSession quit", ex); }
        await DropClientAsync();
        Post(() =>
        {
            bool wasConnected = State == SessionState.Connected;
            State = SessionState.Disconnected;
            StateDetail = null;
            Lag = null;
            StopNotifyTimer();
            IsAway = false;
            _whois.Clear();
            _namesRequested.Clear();
            _pendingBans.Clear();
            CloseListing();
            CloseBanListings();
            ExpireDccOffers();
            ClearUsers();
            LeaveChannels();
            ForgetRejoin();
            FlushOpenChannelsSave();
            AddLine(ServerBuffer, LineKind.System, "", "Desconectado.");
            if (wasConnected) ToScripts("disconnect", ("reason", reason));
        });
    }

    /// <summary>Nothing from the server for this long (despite the lag PINGs) counts as a drop; tests shorten it.</summary>
    internal TimeSpan DeadAfter { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Called by <see cref="SessionManager"/> every 30 s while connected: a PING whose PONG measures the lag. When
    /// nothing at all has come from the server for <see cref="DeadAfter"/>, the connection is dead: it is ended as a
    /// drop, so the reconnect runs.
    /// </summary>
    internal void SendLagPing()
    {
        if (State != SessionState.Connected || _client is not { } c) return;
        if (_time.GetUtcNow() - c.LastReceived >= DeadAfter)
        {
            c.Abort(new IrcRegistrationException(IrcRegistrationFailure.NoResponse,
                $"No data from the server for {DeadAfter.TotalSeconds:0} s."));
            return;
        }
        c.SendLagPing();
    }

    private async Task StartClientAsync()
    {
        int generation = ++_generation;
        _starting = true;
        try
        {
            await StartClientCoreAsync(generation);
        }
        finally
        {
            if (generation == _generation) _starting = false;
        }
    }

    private async Task StartClientCoreAsync(int generation)
    {
        await DropClientAsync();
        if (generation != _generation) return;
        Post(() =>
        {
            State = SessionState.Connecting;
            StateDetail = null;
            _whois.Clear();
            _namesRequested.Clear();
            _pendingBans.Clear();
            AddLine(ServerBuffer, LineKind.System, "", $"Conectando a {Entry.Name} ({Via}) como {ConnectNick}...");
        });

        IrcConnectionOptions options;
        try
        {
            options = await (ResolveOptions?.Invoke(Entry) ?? ResolveOptionsAsync());
        }
        catch (Exception ex)
        {
            if (ex is not ConnectRefusedException) CrashLog.Write("NetworkSession connect", ex);
            // A refusal that retrying cannot fix (no bouncer binary, no host or fingerprint) stays Failed with its
            // message; only a local bouncer that was slow to answer is worth another try.
            bool retry = ex is not ConnectRefusedException { Transient: false };
            if (generation == _generation && _wantConnected) Post(() => OnDropped(SessionState.Failed, ex.Message, retry));
            return;
        }
        // Disconnected, or superseded by a newer attempt, while the options (local bouncer) were being prepared.
        if (generation != _generation || !_wantConnected) return;

        var client = _clientFactory(options);
        _options = options;
        _client = client;
        _saidBouncerLogin = false;
        Wire(client);
        await client.ConnectAsync();
    }

    private async Task DropClientAsync()
    {
        var old = _client;
        _client = null;
        _options = null;
        if (old is null) return;
        try { await old.DisposeAsync(); }
        catch (Exception ex) { CrashLog.Write("NetworkSession dispose", ex); }
    }

    /// <summary>Test seam: replaces <see cref="ResolveOptionsAsync"/>.</summary>
    internal Func<NetworkEntry, Task<IrcConnectionOptions>>? ResolveOptions { get; set; }

    /// <summary>Uses <paramref name="updated"/> from now on (the next connection), renaming the buffers' network.</summary>
    internal void ReplaceEntry(NetworkEntry updated)
    {
        _entry = updated;
        _ignoreSnapshot = [.. updated.Ignores];
        ServerBuffer.Rename(updated.Name);
        foreach (var b in Buffers) b.Rename(updated.Name);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Entry)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Via)));
    }

    private async Task<IrcConnectionOptions> ResolveOptionsAsync()
    {
        if (UsesLocalBouncer)
            return (await PrepareLocalBouncerAsync()).ToConnectionOptions(_config);

        // Fails closed: a proxy without a server never turns into a direct connection that shows the real IP.
        if (!Entry.ViaBouncer && Entry.UseProxy && string.IsNullOrWhiteSpace(Entry.ProxyHost))
            throw new ConnectRefusedException("proxy socks5: indica el servidor del proxy");

        if (Entry.ViaBouncer)
        {
            if (string.IsNullOrWhiteSpace(Entry.BouncerHost))
                throw new ConnectRefusedException("Indica la dirección del bouncer.");
            if (string.IsNullOrWhiteSpace(Entry.BouncerFingerprint))
                throw new ConnectRefusedException("Confirma la huella del certificado del bouncer: conecta la red desde el árbol o con guardar y conectar.");
        }
        return Entry.ToConnectionOptions(_config);
    }

    /// <summary>
    /// Writes the local bouncer config, reloads it (or starts it) when needed, waits for its port and returns the
    /// loopback entry for this network (trust on first use is not needed: its certificate is pinned).
    /// </summary>
    private async Task<NetworkEntry> PrepareLocalBouncerAsync()
    {
        if (LocalBouncerManager.FindBinary() is not { } binary)
            throw new ConnectRefusedException("No se encontró sexyirc-bouncer junto a la app");

        var manager = new LocalBouncerManager(LocalBouncerManager.DefaultConfigDir, binary);
        await LocalBouncerManager.ConfigLock.WaitAsync();
        try
        {
            await Task.Run(() => manager.EnsureStarted(_config));
            _save(_config);                            // keeps the generated local password (and a moved port)
        }
        catch (LocalBouncerPortsBusyException e)
        {
            throw new ConnectRefusedException(e.Message);
        }
        finally
        {
            LocalBouncerManager.ConfigLock.Release();
        }
        if (manager.PortNotice is { } moved) AddLine(ServerBuffer, LineKind.System, "", moved);

        if (!await manager.WaitUntilRunningAsync(LocalBouncerStartTimeout))
            throw new ConnectRefusedException($"El bouncer local no respondió; revisa {manager.LogPath}", transient: true);
        return await Task.Run(() => manager.EntryFor(Entry, _config));
    }

    private void OnDropped(SessionState state, string? detail, bool retry = true)
    {
        bool wasConnected = State == SessionState.Connected;
        bool retrying = retry && _wantConnected && Entry.AutoConnect;
        RememberJoinedForRejoin(retrying);
        State = state;
        StateDetail = detail;
        Lag = null;
        StopNotifyTimer();
        IsAway = false;   // a reconnect ends away on a direct server; through a bouncer it resends 306 on attach
        _whois.Clear();
        _namesRequested.Clear();
        _pendingBans.Clear();
        CloseListing();
        CloseBanListings();
        ExpireDccOffers();
        ClearUsers();
        LeaveChannels();
        if (detail is not null) AddLine(ServerBuffer, LineKind.System, "", detail);
        if (wasConnected) ToScripts("disconnect", ("reason", detail));
        if (retrying) ScheduleRetry();
        RaiseRetryChanged();
    }

    private void ScheduleRetry()
    {
        if (_retryTimer is not null) return;
        var delay = _retryDelay;
        _retryDelay = delay * 2 < MaxRetryDelay ? delay * 2 : MaxRetryDelay;
        _retryAttempt++;
        AddLine(ServerBuffer, LineKind.System, "",
            $"Reconectando en {delay.TotalSeconds:0} s (intento {_retryAttempt})...");

        ITimer? timer = null;
        timer = _time.CreateTimer(_ => _uiPost(() => OnRetryDue(timer)), null, delay, Timeout.InfiniteTimeSpan);
        _retryTimer = timer;
        RaiseRetryChanged();
    }

    private void OnRetryDue(ITimer? timer)
    {
        if (timer is null || !ReferenceEquals(timer, _retryTimer)) return;   // cancelled or replaced
        CancelRetry();
        if (_wantConnected) _ = StartClientAsync();
    }

    private void CancelRetry()
    {
        if (_retryTimer is null) return;
        _retryTimer.Dispose();
        _retryTimer = null;
        RaiseRetryChanged();
    }

    private void RaiseRetryChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RetryPending)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OffersDisconnect)));
    }

    // ---- outbound -------------------------------------------------------

    /// <summary>Sends <paramref name="text"/> as a PRIVMSG to a channel or query buffer of this network (a "=nick" buffer: over its DCC chat).</summary>
    public void Send(Buffer target, string text)
    {
        if (target.Kind == BufferKind.Server || !_byName.TryGetValue(target.Name, out var mine) || !ReferenceEquals(mine, target))
        {
            Post(() => AddLine(target, LineKind.System, "", "Este buffer no es un canal ni un privado de esta red."));
            return;
        }
        if (target.IsDccChat)
        {
            SendChat(target, text, action: false);
            return;
        }
        if (SeveralTargets(target.Name, target)) return;
        if (_client is not { } client || State != SessionState.Connected)
        {
            Post(() => AddLine(target, LineKind.System, "", Presentation.UiText.NotConnected));
            return;
        }
        if (NotJoined(target)) return;
        client.SendMessage(target.Name, text);
    }

    /// <summary>Sends <paramref name="text"/> as a CTCP ACTION (/me) to a channel or query buffer of this network (a "=nick" buffer: over its DCC chat).</summary>
    public void SendAction(Buffer target, string text)
    {
        if (target.Kind == BufferKind.Server || !_byName.TryGetValue(target.Name, out var mine) || !ReferenceEquals(mine, target))
        {
            Post(() => AddLine(target, LineKind.System, "", "Este buffer no es un canal ni un privado de esta red."));
            return;
        }
        if (target.IsDccChat)
        {
            SendChat(target, text, action: true);
            return;
        }
        if (SeveralTargets(target.Name, target)) return;
        if (_client is not { } client || State != SessionState.Connected)
        {
            Post(() => AddLine(target, LineKind.System, "", Presentation.UiText.NotConnected));
            return;
        }
        if (NotJoined(target)) return;
        client.SendAction(target.Name, text);
    }

    // A buffer named "bob,carol" or "#a,#b" (an echo of a multi-target message): one target per message, nothing is sent.
    private bool SeveralTargets(string name, Buffer notice)
    {
        if (!name.Contains(',')) return false;
        Post(() => AddLine(notice, LineKind.System, "", "un solo destino por mensaje"));
        return true;
    }

    // Out of a channel (kicked, parted): nothing is sent, the user is told how to come back.
    private bool NotJoined(Buffer target)
    {
        if (target.Kind != BufferKind.Channel || target.IsJoined) return false;
        Post(() => AddLine(target, LineKind.System, "", $"no estás en {target.Name} · /join {target.Name} para volver"));
        return true;
    }

    /// <summary>Sends <paramref name="text"/> as a PRIVMSG to any target (nick or channel); the echo shows it in its buffer.</summary>
    public void SendTo(string target, string text)
    {
        if (!IrcTargets.IsValidTarget(target))
        {
            Post(() => AddLine(ActiveOrServer(), LineKind.System, "", $"destino no válido: {new string(target.Where(c => !char.IsControl(c)).ToArray())}"));
            return;
        }
        if (!TryClient(out var client)) return;
        client.SendMessage(target, text);
    }

    public void SendNotice(string target, string text)
    {
        if (SeveralTargets(target, ActiveOrServer())) return;
        if (!TryClient(out var client)) return;
        client.SendNotice(target, text);
    }

    /// <summary>Sends a CTCP request and notes it in the active buffer (the reply arrives as a line of its own).</summary>
    public void SendCtcp(string target, string command, string? args)
    {
        if (!TryClient(out var client)) return;
        client.SendCtcp(target, command, args);
        AddLine(ActiveOrServer(), LineKind.System, "", $"CTCP {command} enviado a {target}");
    }

    /// <summary>Asks for the members of <paramref name="channel"/>; the answer is written to the active buffer.</summary>
    public void RequestNames(string channel)
    {
        if (!TryClient(out var client)) return;
        _namesRequested.Add(channel);
        client.Send($"NAMES {channel}");
    }

    /// <summary>
    /// Removes a channel or query buffer; a channel we are in is parted first, a "=nick" buffer closes its DCC chat.
    /// False (nothing done) for the server buffer or one that is not this network's.
    /// </summary>
    public bool CloseBuffer(Buffer b)
    {
        if (b.Kind == BufferKind.Server || !_byName.TryGetValue(b.Name, out var mine) || !ReferenceEquals(mine, b)) return false;
        if (b.Kind == BufferKind.Channel && b.IsJoined) SendRaw($"PART {b.Name}");
        if (b.Kind == BufferKind.Channel) ForgetChannel(b.Name);
        if (b.IsDccChat) CloseChatOf(b);
        _byName.Remove(b.Name);
        Buffers.Remove(b);
        if (_users.Remove(b)) UsersChanged?.Invoke(this, b);
        return true;
    }

    private bool TryClient(out IrcClient client)
    {
        if (_client is { } c && State == SessionState.Connected)
        {
            client = c;
            return true;
        }
        Post(() => AddLine(ActiveOrServer(), LineKind.System, "", Presentation.UiText.NotConnected));
        client = null!;
        return false;
    }

    /// <summary>The buffer on screen, supplied by <see cref="SessionManager"/>.</summary>
    internal Func<Buffer?>? ActiveBuffer { get; set; }

    /// <summary>The active buffer when it belongs to this network, else the server buffer.</summary>
    internal Buffer ActiveOrServer() =>
        ActiveBuffer?.Invoke() is { } a && (ReferenceEquals(a, ServerBuffer) || Buffers.Contains(a)) ? a : ServerBuffer;

    /// <summary>Sends a raw protocol line; false (nothing sent) when this network is not connected.</summary>
    public bool SendRaw(string line)
    {
        if (_client is not { } client || State != SessionState.Connected) return false;
        // What the client would send: from the first CR, LF or NUL on is dropped, so the services check sees the same text.
        int cut = line.AsSpan().IndexOfAny('\r', '\n', '\0');
        if (cut >= 0) line = line[..cut];
        // A PRIVMSG/NOTICE to services among other targets: the echo of the others is not logged.
        var parsed = IrcMessageParser.Parse(line);
        if (parsed.Command == "JOIN") RememberKeys(parsed);
        if (parsed.Command is "PRIVMSG" or "NOTICE" && parsed.GetParam(0) is { } to && parsed.GetParam(1) is { } text)
            _echoGuard.ExpectIfServices(parsed.Command, to, text);
        client.Send(line);
        return true;
    }

    /// <summary>The query buffer for <paramref name="nick"/>, created if needed; <paramref name="nick"/> must be a <see cref="IrcTargets.IsValidTarget"/>.</summary>
    public Buffer OpenQuery(string nick) =>
        nick.Contains(',') ? throw new ArgumentException("un privado tiene un solo destino", nameof(nick))
            : !IrcTargets.IsValidTarget(nick) ? throw new ArgumentException("destino no válido", nameof(nick))
            : GetOrAdd(nick, BufferKind.Query);

    // ---- inbound routing --------------------------------------------------

    private void Wire(IrcClient c)
    {
        WireProtocol(c);
        WireNotify(c);
        WireKickInvite(c);
        WireCtcp(c);
        c.StateChanged += (_, e) => PostFor(c, () => OnClientState(c, e));
        c.LagChanged += (_, _) => PostFor(c, () => Lag = c.Lag);
        c.ServerNotice += (_, e) =>
        {
            // The server's ERROR (read here, set just before) is said by the line of the drop that follows it.
            if (ReferenceEquals(e.Text, c.LastServerError)) return;
            PostFor(c, () => AddLine(ServerBuffer, LineKind.System, "", e.Text));
        };
        c.Problem += (_, e) => PostFor(c, () => OnProblem(e));

        c.ChatMessage += (_, e) =>
        {
            if (!e.IsSelf && IsIgnored(c, e.SourceMask)) return;
            if (e.IsSelf && e.Target is { } hidden && _hiddenEchoes.Consume(e.IsNotice ? "NOTICE" : "PRIVMSG", hidden, e.Text)) return;
            // For scripts, a private message or notice to us has our nick as its target, not the sender's.
            string? scriptTarget = e.Scope == MessageScope.Channel ? e.Target : c.Nick;
            string plain = IrcFormatting.StripCodes(e.Text);
            bool mention = !e.IsSelf && (Buffer.IsMention(plain, c.Nick) || HighlightWords.Matches(HighlightSnapshot, plain));
            bool noLog = e.IsSelf && e.Target is { } t
                && _echoGuard.Consume(e.IsNotice ? "NOTICE" : "PRIVMSG", t, e.Text);
            bool fromServer = IsFromServer(e, c.ServerName);     // read here: the client's state at this message
            PostFor(c, () =>
            {
                var kind = e.IsAction ? LineKind.Action : e.IsNotice ? LineKind.Notice : LineKind.Message;
                var line = new BufferLine(e.Time, kind, e.Sender, plain,
                    e.IsSelf, e.IsHistory, mention, NoLog: noLog, Formatted: plain == e.Text ? null : e.Text);
                var b = RouteChat(e, fromServer);
                // A bouncer replay of something already in the local log is not shown again.
                if (line.IsHistory && Log is { } log && _config.Log && ChatLog.IsLogged(b) && log.Contains(Entry.Name, b.Name, line))
                    return;
                b.Add(line);
                if (e.IsSelf || e.IsHistory) return;
                if (e.IsNotice) ToScripts("notice", ("target", scriptTarget), ("nick", e.Sender), ("text", plain));
                else
                    ToScripts("message", ("target", scriptTarget), ("nick", e.Sender), ("text", plain), ("action", e.IsAction),
                        ("private", e.Scope != MessageScope.Channel));
            });
        };

        c.Joined += (_, e) =>
        {
            bool self = SameNick(e.Nick, c.Nick);
            var users = SnapshotUsers(c, e.Channel);
            PostFor(c, () =>
            {
                var b = self && IrcTargets.IsValidTarget(e.Channel) ? GetOrAdd(e.Channel, BufferKind.Channel) : Find(e.Channel);
                if (b is null) return;
                if (self) b.IsJoined = true;
                AddLine(b, LineKind.Join, e.Nick, $"{e.Nick} entró a {e.Channel}", self);
                if (self) OnOwnJoin(b);
                SetUsers(b, users);
                ToScripts("join", ("channel", e.Channel), ("nick", e.Nick), ("self", self));
            });
        };

        c.Parted += (_, e) =>
        {
            bool self = SameNick(e.Nick, c.Nick);
            var users = SnapshotUsers(c, e.Channel);
            PostFor(c, () =>
            {
                if (self) ForgetChannel(e.Channel);
                if (Find(e.Channel) is not { } b) return;
                if (self) b.IsJoined = false;
                AddLine(b, LineKind.Part, e.Nick, $"{e.Nick} salió de {e.Channel}{Reason(e.Reason)}", self);
                SetUsers(b, users);
                ToScripts("part", ("channel", e.Channel), ("nick", e.Nick), ("reason", e.Reason), ("self", self));
            });
        };

        c.UserQuit += (_, e) =>
        {
            var users = e.Channels.ToDictionary(ch => ch, ch => SnapshotUsers(c, ch), StringComparer.OrdinalIgnoreCase);
            PostFor(c, () =>
            {
                foreach (var b in ChannelBuffers(e.Channels))
                {
                    AddLine(b, LineKind.Quit, e.Nick, $"{e.Nick} se desconectó{Reason(e.Reason)}");
                    SetUsers(b, users[b.Name]);
                }
                if (Find(e.Nick) is { Kind: BufferKind.Query } q)
                    AddLine(q, LineKind.Quit, e.Nick, $"{e.Nick} se desconectó{Reason(e.Reason)}");
                ToScripts("quit", ("nick", e.Nick), ("reason", e.Reason));
            });
        };

        c.NickChanged += (_, e) =>
        {
            // The client renamed the member already: the new nick marks the channels to tell.
            var channels = c.Channels.Where(ch => ch.TryGet(e.NewNick, out IrcUser _)).Select(ch => ch.Name).ToList();
            var users = channels.ToDictionary(ch => ch, ch => SnapshotUsers(c, ch), StringComparer.OrdinalIgnoreCase);
            bool self = SameNick(e.NewNick, c.Nick);
            PostFor(c, () =>
            {
                string text = $"{e.OldNick} ahora es {e.NewNick}";
                foreach (var b in ChannelBuffers(channels))
                {
                    AddLine(b, LineKind.Nick, e.OldNick, text, self);
                    SetUsers(b, users[b.Name]);
                }
                if (Find(e.OldNick) is { Kind: BufferKind.Query } q) AddLine(q, LineKind.Nick, e.OldNick, text, self);
                if (self)
                {
                    Nick = e.NewNick;
                    AddLine(ServerBuffer, LineKind.Nick, e.OldNick, text, self: true);
                }
                ToScripts("nick", ("nick", e.OldNick), ("newNick", e.NewNick), ("self", self));
            });
        };

        c.TopicChanged += (_, e) => PostFor(c, () =>
        {
            if (Find(e.Channel) is not { } b) return;
            string topic = IrcFormatting.StripCodes(e.Topic);
            b.Topic = topic;
            AddLine(b, LineKind.Topic, "", $"topic: {topic}");
        });

        c.UserListChanged += (_, e) =>
        {
            var users = SnapshotUsers(c, e.Channel);
            PostFor(c, () =>
            {
                if (Find(e.Channel) is { } b) SetUsers(b, users);
            });
        };
    }

    private void OnClientState(IrcClient c, ConnectionStateEventArgs e)
    {
        switch (e.State)
        {
            case ConnectionState.Connecting or ConnectionState.Registering:
                State = SessionState.Connecting;
                break;
            case ConnectionState.Registered:
                State = SessionState.Connected;
                StateDetail = null;
                Nick = c.Nick;
                _retryDelay = FirstRetryDelay;
                _retryAttempt = 0;
                if (c.RejectedNick is { } taken && !SameNick(taken, c.Nick))
                    AddLine(ServerBuffer, LineKind.System, "", $"{taken} está en uso; conectado como {c.Nick} · /nick para cambiarlo");
                StartNotifyTimer();
                Rejoin(c);
                ToScripts("connect");
                RunConnectCommands();
                break;
            case ConnectionState.Disconnected or ConnectionState.Failed:
                {
                    var ctx = Context(registered: State == SessionState.Connected);
                    string? serverError = c.LastServerError;
                    string? text = e.Error is null && e.Detail is null ? null : ConnectionErrorText.Describe(e.Error, e.Detail, ctx, serverError);
                    // The bouncer login was already said when SASL failed.
                    if (_saidBouncerLogin && text == ConnectionErrorText.BouncerCredentials) text = null;
                    bool permanent = ConnectionErrorText.IsPermanent(e.Error, ctx, serverError) || _saidBouncerLogin;
                    OnDropped(e.State == ConnectionState.Failed ? SessionState.Failed : SessionState.Disconnected, text, retry: !permanent);
                    if (text is null && permanent) StateDetail = ConnectionErrorText.BouncerCredentials;
                }
                break;
        }
    }

    /// <summary>
    /// The buffer for a chat line: the channel, the query with the other party (also for our own echoed lines),
    /// or the server buffer for notices from the server itself.
    /// </summary>
    private Buffer RouteChat(ChatMessageEventArgs e, bool fromServer)
    {
        // A name no buffer may have (control characters, ':'…) goes to the server buffer. An echo of a multi-target
        // line keeps its "bob,carol" buffer, from which nothing can be sent.
        if (e.Target is not { Length: > 0 } target || !IrcTargets.IsValidTargetList(target)) return ServerBuffer;
        if (e.Scope == MessageScope.Channel) return GetOrAdd(target, BufferKind.Channel);
        // "=nick" belongs to DCC chats; no IRC nick starts with '=', so such a sender never reaches one.
        if (e.Scope == MessageScope.Private && !fromServer && !target.StartsWith('=')) return GetOrAdd(target, BufferKind.Query);
        return ServerBuffer;
    }

    // A notice comes from the server when: it is addressed to "*" or "AUTH" (pre-registration), or we are not
    // registered yet (no RPL_WELCOME: only the server talks to us, and it may have a dot-less name such as
    // "homelab"), or the sender has a '.' (nicks cannot), or it is the server named by RPL_WELCOME (e.g. the
    // bouncer's own "sexyirc-bouncer").
    private static bool IsFromServer(ChatMessageEventArgs e, string? serverName) =>
        e.IsNotice && !e.IsSelf
        && (serverName is null || e.Target is "*" || string.Equals(e.Target, "AUTH", StringComparison.OrdinalIgnoreCase)
            || e.Sender.Length == 0 || e.Sender == "?" || e.Sender.Contains('.') || SameNick(e.Sender, serverName));

    private ConnectionContext Context(bool registered) => new(
        _options?.Host ?? Entry.Host, _options?.Port ?? Entry.Port, _options?.UseTls ?? Entry.UseTls,
        ViaBouncer: Entry.ViaBouncer || UsesLocalBouncer || _options?.CertificateFingerprint is { Length: > 0 },
        Registered: registered);

    // ---- buffers ----------------------------------------------------------

    /// <summary>The channel or query buffer called <paramref name="name"/> (any case), or null.</summary>
    public Buffer? FindBuffer(string name) => Find(name);

    private Buffer? Find(string name) => _byName.GetValueOrDefault(name);

    private IEnumerable<Buffer> ChannelBuffers(IEnumerable<string> names) =>
        names.Select(Find).OfType<Buffer>().Where(b => b.Kind == BufferKind.Channel).ToList();

    private Buffer GetOrAdd(string name, BufferKind kind)
    {
        if (_byName.TryGetValue(name, out var existing)) return existing;
        var b = new Buffer(Entry.Name, name, kind) { CaseMapping = CaseMapping };
        _byName[name] = b;
        Buffers.Add(b);
        return b;
    }

    private void AddLine(Buffer b, LineKind kind, string nick, string text, bool self = false) =>
        b.Add(new BufferLine(_time.GetUtcNow(), kind, nick, IrcFormatting.StripCodes(text), self, IsHistory: false, IsMention: false));

    private static string Reason(string? reason) =>
        string.IsNullOrEmpty(reason) ? "" : $" ({reason})";

    private static bool SameNick(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Post(Action action) => _uiPost(() =>
    {
        try { action(); }
        catch (Exception ex) { CrashLog.Write("NetworkSession event", ex); }
    });

    /// <summary>Posts <paramref name="action"/>, dropped if <paramref name="c"/> is no longer this session's client.</summary>
    private void PostFor(IrcClient c, Action action) => Post(() =>
    {
        if (ReferenceEquals(c, _client)) action();
    });

    /// <summary>Where this session's events for scripts go (<see cref="SessionManager"/>: its script host).</summary>
    internal Action<NetworkSession, ScriptEvent>? ScriptSink { get; set; }

    // UI thread, after the event's line was added; the values were copied on the IRC thread.
    private void ToScripts(string type, params (string Key, object? Value)[] fields) =>
        ScriptSink?.Invoke(this, new ScriptEvent(type, fields.ToDictionary(f => f.Key, f => f.Value)));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    /// <summary>
    /// A connection that cannot be attempted; its message is shown to the user as is. Only a <paramref name="transient"/>
    /// one schedules a reconnect.
    /// </summary>
    internal sealed class ConnectRefusedException(string message, bool transient = false) : Exception(message)
    {
        public bool Transient { get; } = transient;
    }
}
