using System.Collections.ObjectModel;
using System.ComponentModel;
using SexyIRC.App.Model.Dcc;
using SexyIRC.App.Model.Scripts;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>
/// All configured networks, each with its own <see cref="NetworkSession"/>; any number of them can be connected at
/// once. Tracks the active buffer and measures lag every 30 s on connected networks.
/// </summary>
/// <remarks>
/// <c>uiPost</c> runs an action on the UI thread; IRC events reach the buffers only through it. The public members
/// are meant to be called on the UI thread.
/// </remarks>
public sealed class SessionManager : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan LagInterval = TimeSpan.FromSeconds(30);
    // How long a channel opened with OpenChannel waits for its JOIN to come to the front.
    private static readonly TimeSpan ActivateOnJoinTimeout = TimeSpan.FromSeconds(30);

    private readonly NetworkConfig _config;
    private readonly Action<NetworkConfig> _save;
    private readonly Func<IrcConnectionOptions, IrcClient> _clientFactory;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _time;
    private readonly ChatLog? _log;
    private readonly IAlertSound? _sound;
    private readonly DccOptions _dcc;
    private readonly AlertPolicy _alerts;
    // Desktop notifications follow the alert rules with their own rate limit.
    private readonly AlertPolicy _notices;
    private readonly ITimer _lagTimer;
    private Buffer? _active;
    // A channel asked for with OpenChannel that we were not in: its buffer comes to the front when it is created,
    // until the deadline or until the server refuses the JOIN.
    private (NetworkSession Session, string Channel, DateTimeOffset Until)? _activateOnJoin;

    public SessionManager(NetworkConfig config, Func<IrcConnectionOptions, IrcClient> clientFactory, Action<Action> uiPost,
        TimeProvider? time = null, Action<NetworkConfig>? save = null, ChatLog? log = null, IAlertSound? sound = null,
        DccOptions? dcc = null)
    {
        _config = config;
        _save = save ?? (c => c.Save());
        _clientFactory = clientFactory;
        _uiPost = uiPost;
        _time = time ?? TimeProvider.System;
        _log = log;
        _sound = sound;
        _dcc = dcc ?? DccOptions.Default;
        _alerts = new AlertPolicy(_time);
        _notices = new AlertPolicy(_time);
        foreach (var entry in config.Networks)
            Sessions.Add(NewSession(entry));
        if (config.LoadNotice is { } notice && Sessions.Count > 0)
            Sessions[0].ServerBuffer.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", notice,
                IsSelf: false, IsHistory: false, IsMention: false));
        _lagTimer = _time.CreateTimer(_ => uiPost(SendLagPings), null, LagInterval, LagInterval);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether the app window has focus; an open buffer rings only while it does not.</summary>
    public Func<bool> WindowFocused { get; set; } = () => true;

    /// <summary>
    /// Shows desktop notifications for mentions and private messages while the window is not focused (when
    /// <see cref="NetworkConfig.Notifications"/>); null: none (tests inject a fake).
    /// </summary>
    public IDesktopNotifier? Notifier { get; set; }

    internal TimeProvider Time => _time;

    internal NetworkConfig Config => _config;

    /// <summary>The user's scripts, when they are loaded.</summary>
    public ScriptHost? Scripts { get; set; }

    /// <summary>Where unexpected errors of background work go (the crash log; tests swap it).</summary>
    internal Action<string, object?> ReportError { get; set; } = CrashLog.Write;

    internal void Post(Action action) => _uiPost(action);

    /// <summary>
    /// One session per <see cref="NetworkConfig.Networks"/> entry, in the same order, plus the temporary sessions of
    /// <c>/connect</c>, which are not in the config until saved with [guardar red] (<see cref="SaveTemporary"/>).
    /// </summary>
    public ObservableCollection<NetworkSession> Sessions { get; } = [];

    /// <summary>The buffer on screen; it is the only one marked <see cref="Buffer.IsOpen"/>.</summary>
    public Buffer? Active
    {
        get => _active;
        set
        {
            if (ReferenceEquals(_active, value)) return;
            if (_active is not null) _active.IsOpen = false;
            _active = value;
            if (value is not null) value.IsOpen = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Active)));
        }
    }

    /// <summary>Every buffer, network by network, each network's server buffer first.</summary>
    public IEnumerable<Buffer> AllBuffers => Sessions.SelectMany(s => s.Buffers.Prepend(s.ServerBuffer));

    /// <summary>Connects <paramref name="s"/> and marks it to connect again at the next start.</summary>
    public async Task ConnectAsync(NetworkSession s)
    {
        s.Entry.AutoConnect = true;
        _save(_config);
        await s.ConnectAsync();
    }

    /// <summary>Disconnects <paramref name="s"/> and stops connecting it at start; its server buffer says how to come back.</summary>
    public async Task DisconnectAsync(NetworkSession s, string? reason = null)
    {
        s.Entry.AutoConnect = false;
        _save(_config);
        await s.DisconnectAsync(reason);
        // Posted like the session's own "Desconectado.", so it comes right after it.
        _uiPost(() =>
        {
            if (Sessions.Contains(s)) ServerLine(s, Presentation.UiText.Disconnected);
        });
    }

    /// <summary>
    /// Shows <see cref="Presentation.UiText.ConnectHint"/> in the server buffer of every network that is down and has
    /// nothing to show yet (the first start: the default networks do not connect by themselves). Never logged.
    /// </summary>
    public void ShowConnectHints()
    {
        foreach (var s in Sessions)
            if (s.ServerBuffer.Lines.Count == 0 && s.State == SessionState.Disconnected && !s.Entry.AutoConnect)
                s.ServerBuffer.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", Presentation.UiText.ConnectHint,
                    IsSelf: false, IsHistory: false, IsMention: false, NoLog: true));
    }

    /// <summary>
    /// Saves the nick <paramref name="s"/> has now as the user's nick: the network's own nick when it uses one,
    /// the shared one otherwise; says so in the server buffer.
    /// </summary>
    public bool SaveNick(NetworkSession s)
    {
        if (!Sessions.Contains(s) || s.State != SessionState.Connected) return false;
        string nick = s.Nick;
        if (s.UsesSharedNick)
        {
            _config.Nick = nick;
            ServerLine(s, $"nick guardado: {nick} (todas las redes)");
        }
        else
        {
            s.Entry.Nick = nick;
            ServerLine(s, $"nick guardado: {nick} (solo {s.Entry.Name})");
        }
        _save(_config);
        return true;
    }

    /// <summary>
    /// Opens <paramref name="channel"/> on <paramref name="s"/> as <see cref="OpenChannel"/> does once the network is
    /// connected (now, when it already is). Given up when the user disconnects it, or by calling the returned action.
    /// </summary>
    public Action JoinWhenConnected(NetworkSession s, string channel, string? key = null)
    {
        if (s.State == SessionState.Connected)
        {
            OpenChannel(s, channel, key);
            return () => { };
        }
        PropertyChangedEventHandler? handler = null;
        void Stop() => s.PropertyChanged -= handler;
        handler = (_, e) =>
        {
            if (e.PropertyName is not (nameof(NetworkSession.State) or nameof(NetworkSession.OffersDisconnect))) return;
            if (s.State == SessionState.Connected)
            {
                Stop();
                OpenChannel(s, channel, key);
            }
            else if (s.State is SessionState.Disconnected or SessionState.Failed && !s.OffersDisconnect) Stop();   // given up
        };
        s.PropertyChanged += handler;
        return Stop;
    }

    /// <summary>Adds <paramref name="entry"/> to the config (if it is not there yet), saves it and returns its new session.</summary>
    public NetworkSession AddNetwork(NetworkEntry entry)
    {
        if (!_config.Networks.Contains(entry)) _config.Networks.Add(entry);
        _save(_config);
        var s = NewSession(entry);
        Sessions.Add(s);
        return s;
    }

    /// <summary>
    /// Joins a server for <c>/connect</c> without saving it: a new session (never in the config, so not connected at
    /// the next start) comes to the front with an offer to save it, and connects. A failure to connect is logged and
    /// said in its server buffer.
    /// </summary>
    public async Task<NetworkSession> ConnectTemporaryAsync(ConnectRequest request)
    {
        var entry = new NetworkEntry
        {
            Name = FreeName(request.Host),
            Host = request.Host,
            Port = request.Port,
            UseTls = request.Tls,
            Nick = request.Nick ?? "",
            Autojoin = string.Join(' ', request.Join),
            AutoConnect = true,
        };
        var s = NewSession(entry);
        Sessions.Add(s);
        Active = s.ServerBuffer;
        ServerLine(s, "red sin guardar · [guardar red]", LineAction.SaveNetwork);
        try
        {
            await s.ConnectAsync();
        }
        catch (Exception ex)
        {
            ReportError("Conectar", ex);
            ServerLine(s, "no se pudo conectar");
        }
        return s;
    }

    /// <summary>Adds the network of a <c>/connect</c> session to the config and saves it; false when it was already saved or the session is closed.</summary>
    public bool SaveTemporary(NetworkSession s)
    {
        if (!Sessions.Contains(s)) return false;           // closed meanwhile: nothing to save
        if (s.IsSaved)
        {
            ServerLine(s, "esta red ya está guardada");
            return false;
        }
        _config.Networks.Add(s.Entry);
        _save(_config);
        ServerLine(s, "red guardada");
        return true;
    }

    // A name that is neither a saved network's nor a live session's: "host", then "host (2)", "host (3)"…
    private string FreeName(string host)
    {
        bool Taken(string n) => _config.Networks.Any(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))
                                || Sessions.Any(x => string.Equals(x.Entry.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(host)) return host;
        for (int i = 2; ; i++)
            if (!Taken($"{host} ({i})")) return $"{host} ({i})";
    }

    private void ServerLine(NetworkSession s, string text, LineAction action = LineAction.None) =>
        s.ServerBuffer.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", text, IsSelf: false, IsHistory: false,
            IsMention: false, Action: action));

    /// <summary>Disconnects <paramref name="s"/>, removes it and its network from the config, and saves.</summary>
    public async Task RemoveNetworkAsync(NetworkSession s)
    {
        if (!Sessions.Contains(s)) return;
        if (_active is not null && (ReferenceEquals(_active, s.ServerBuffer) || s.Buffers.Contains(_active)))
            Active = null;
        Sessions.Remove(s);
        _config.Networks.Remove(s.Entry);
        _save(_config);
        s.CloseDcc();
        await s.DisconnectAsync();
    }

    /// <summary>
    /// Replaces the settings of <paramref name="s"/> with <paramref name="updated"/> (keeping its AutoConnect mark) and
    /// saves; a connected or connecting network reconnects with them. Its buffers are kept.
    /// </summary>
    public async Task UpdateNetworkAsync(NetworkSession s, NetworkEntry updated)
    {
        var old = s.Entry;
        updated.AutoConnect = old.AutoConnect;
        int index = _config.Networks.IndexOf(old);
        if (index >= 0) _config.Networks[index] = updated;
        else _config.Networks.Add(updated);
        _save(_config);

        bool wasUp = s.State is SessionState.Connected or SessionState.Connecting;
        s.ReplaceEntry(updated);
        if (!wasUp) return;
        await s.DisconnectAsync();
        await s.ConnectAsync();
    }

    /// <summary>
    /// Closes a channel (leaving it) or query. When it is the active buffer, <see cref="Active"/> moves to the previous
    /// buffer of its network, or to the server buffer.
    /// </summary>
    public void Close(Buffer b)
    {
        var s = Sessions.FirstOrDefault(x => x.Buffers.Contains(b));
        if (s is null) return;
        if (ReferenceEquals(_active, b))
        {
            int i = s.Buffers.IndexOf(b);
            Active = i > 0 ? s.Buffers[i - 1] : s.ServerBuffer;
        }
        s.CloseBuffer(b);
    }

    /// <summary>
    /// Activates the channel <paramref name="channel"/> of <paramref name="s"/> (joining it again when we are out of
    /// it); one we never joined is joined and its new buffer comes to the front when it arrives. Not connected: says
    /// <see cref="Presentation.UiText.NotConnected"/> in the active buffer. A JOIN refused by the server, or not answered within 30 s, brings nothing
    /// to the front later.
    /// </summary>
    public void OpenChannel(NetworkSession s, string channel, string? key = null)
    {
        var b = s.FindBuffer(channel) is { Kind: BufferKind.Channel } found ? found : null;
        if (b is not null) Active = b;
        if (b is { IsJoined: true }) return;
        if (!s.SendRaw(key is { Length: > 0 } ? $"JOIN {channel} {key}" : $"JOIN {channel}"))
        {
            if (Active is { } a)
                a.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", Presentation.UiText.NotConnected, IsSelf: false, IsHistory: false, IsMention: false));
            return;
        }
        _activateOnJoin = b is null ? (s, channel, _time.GetUtcNow() + ActivateOnJoinTimeout) : null;
    }

    /// <summary>Connects the networks marked <see cref="NetworkEntry.AutoConnect"/>.</summary>
    public Task ConnectAutoAsync() =>
        Task.WhenAll(Sessions.Where(s => s.Entry.AutoConnect).Select(s => s.ConnectAsync()));

    /// <summary>
    /// Sends QUIT to every network that is up, connecting or waiting to retry, as the app closes. Unlike
    /// <see cref="DisconnectAsync"/> it keeps each AutoConnect mark, so they connect again at the next start.
    /// </summary>
    public Task QuitAllAsync() =>
        Task.WhenAll(Sessions.Where(s => s.OffersDisconnect || s.State == SessionState.Connected).Select(s => s.DisconnectAsync()));

    /// <summary>Channel or query number <paramref name="oneBased"/> of <paramref name="s"/> (the server buffer has no number).</summary>
    public Buffer? BufferByIndex(NetworkSession s, int oneBased) =>
        oneBased >= 1 && oneBased <= s.Buffers.Count ? s.Buffers[oneBased - 1] : null;

    /// <summary>Moves <see cref="Active"/> by <paramref name="delta"/> through <see cref="AllBuffers"/>, wrapping around.</summary>
    public Buffer? Step(int delta)
    {
        var all = AllBuffers.ToList();
        if (all.Count == 0) return null;
        int index = _active is null ? -1 : all.IndexOf(_active);
        int next = index < 0
            ? (delta > 0 ? delta - 1 : delta) % all.Count
            : (index + delta) % all.Count;
        if (next < 0) next += all.Count;
        Active = all[next];
        return Active;
    }

    /// <summary>The words that count as a mention (lowercase).</summary>
    public IReadOnlyList<string> Highlights => _config.Highlights;

    /// <summary>Adds <paramref name="word"/> (stored lowercase); false when it was already there or empty.</summary>
    public bool AddHighlight(string word)
    {
        if (HighlightWords.Normalize(word) is not { } w || _config.Highlights.Contains(w)) return false;
        _config.Highlights.Add(w);
        HighlightsChanged();
        return true;
    }

    public bool RemoveHighlight(string word)
    {
        if (HighlightWords.Normalize(word) is not { } w || !_config.Highlights.Remove(w)) return false;
        HighlightsChanged();
        return true;
    }

    /// <summary>"IP para DCC" (shared by every network); "" = automatic.</summary>
    public string DccIp => _config.DccIp;

    /// <summary>Sets and saves "IP para DCC"; "" = automatic.</summary>
    public void SetDccIp(string address)
    {
        _config.DccIp = address;
        _save(_config);
    }

    private void HighlightsChanged()
    {
        _save(_config);
        var snapshot = _config.Highlights.ToArray();
        foreach (var s in Sessions) s.HighlightSnapshot = snapshot;
    }

    private NetworkSession NewSession(NetworkEntry entry)
    {
        var s = new NetworkSession(entry, _config, _clientFactory, _uiPost, _time, _save, _dcc)
        {
            ActiveBuffer = () => Active,
            Log = _log,
            ScriptSink = (session, e) => Scripts?.Dispatch(session, e),
        };
        s.Buffers.CollectionChanged += (_, e) =>
        {
            foreach (Buffer b in e.NewItems ?? Array.Empty<Buffer>())
            {
                OnBufferCreated(b);
                if (_activateOnJoin is { } want && ReferenceEquals(want.Session, s)
                    && string.Equals(want.Channel, b.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _activateOnJoin = null;
                    if (_time.GetUtcNow() <= want.Until) Active = b;
                }
            }
        };
        s.JoinRefused += (_, channel) =>
        {
            if (_activateOnJoin is { } want && ReferenceEquals(want.Session, s)
                && string.Equals(want.Channel, channel, StringComparison.OrdinalIgnoreCase))
                _activateOnJoin = null;
        };
        return s;
    }

    private bool Logs(Buffer b) => _log is not null && _config.Log && ChatLog.IsLogged(b);

    // Runs inside Buffers.Add, before the first live line: the local log tail goes in first (FromLog lines) so that
    // the "historial local" separator shows. Tail is byte-capped, so this I/O on the UI thread stays short.
    private void OnBufferCreated(Buffer b)
    {
        if (Logs(b))
            foreach (var l in _log!.Tail(b.Network, b.Name)) b.Add(l);
        b.LineAdded += (_, l) => OnLineAdded(b, l);
    }

    private void OnLineAdded(Buffer b, BufferLine l)
    {
        // Lines loaded from the log (FromLog) and system lines are never written back.
        if (Logs(b) && ChatLog.ShouldLog(l)) _log!.Append(b.Network, b.Name, l);
        bool focused = WindowFocused();
        if (_sound is not null && _alerts.ShouldAlert(b, l, focused, _config.Sound)) _sound.Play();
        if (Notifier is { } notifier && _notices.ShouldAlert(b, l, focused, _config.Notifications && !focused))
            notifier.Notify(DesktopNotice.Title(b), DesktopNotice.Body(b, l));
    }

    private void SendLagPings()
    {
        foreach (var s in Sessions) s.SendLagPing();
    }

    /// <summary>Stops the lag timer, every DCC offer and transfer, and the scripts.</summary>
    public void Dispose()
    {
        _lagTimer.Dispose();
        foreach (var s in Sessions) s.CloseDcc();
        Scripts?.Dispose();
    }
}
