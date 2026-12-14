using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// What happens around a (re)connection: the channels to rejoin, OpenChannels, the connect commands and the
// registration problems worth a line.
public sealed partial class NetworkSession
{
    private static readonly TimeSpan OpenChannelsSaveDelay = TimeSpan.FromSeconds(2);

    // UI thread only. Channels we were in when the connection dropped (with their key), rejoined at the next welcome.
    private readonly Dictionary<string, string?> _rejoin = new(StringComparer.OrdinalIgnoreCase);
    // Channels whose own JOIN after a drop says "de vuelta en".
    private readonly HashSet<string> _awaitingRejoin = new(StringComparer.OrdinalIgnoreCase);
    // Keys used for channels (autojoin "#c:clave", /join #c clave, OpenChannels).
    private readonly Dictionary<string, string> _channelKeys = new(StringComparer.OrdinalIgnoreCase);
    private ITimer? _openChannelsSaveTimer;
    // The bouncer login failure was already said (SASL 904 through a bouncer): the drop does not repeat it nor retry.
    private bool _saidBouncerLogin;

    /// <summary>
    /// A connect command (<see cref="NetworkEntry.ConnectCommands"/>) to run as if typed in the server buffer; raised
    /// on the UI thread, once per command and in order, after the registration. Messages to services are sent by the
    /// session itself (their text is never shown nor logged) and are not raised.
    /// </summary>
    public event EventHandler<string>? ConnectCommandDue;

    // Own echoes of connect commands sent to services: never shown (they may carry a password).
    private readonly OwnEchoGuard _hiddenEchoes = new(TimeProvider.System);

    // ---- rejoin -----------------------------------------------------------

    // A hand-edited config may hold null.
    private List<string> OpenChannels => Entry.OpenChannels ??= [];

    /// <summary>On a drop: notes the joined channels for the rejoin and tells each of them.</summary>
    private void RememberJoinedForRejoin(bool retrying)
    {
        foreach (var b in Buffers.Where(b => b is { Kind: BufferKind.Channel, IsJoined: true }))
        {
            _rejoin[b.Name] = _channelKeys.GetValueOrDefault(b.Name);
            AddLine(b, LineKind.System, "", retrying ? "conexión perdida · reconectando…" : "conexión perdida");
        }
    }

    /// <summary>A disconnection by hand: nothing is pending to rejoin (<see cref="NetworkEntry.OpenChannels"/> stays).</summary>
    private void ForgetRejoin()
    {
        _rejoin.Clear();
        _awaitingRejoin.Clear();
    }

    /// <summary>
    /// At the welcome: joins the channels we were in before the drop and <see cref="NetworkEntry.OpenChannels"/>,
    /// except those the client already joins as autojoin. Through a bouncer nothing is sent: the bouncer keeps the
    /// channels and replays their JOIN.
    /// </summary>
    private void Rejoin(IrcClient c)
    {
        var autojoin = IrcJoin.ParseAll(_options?.AutoJoinChannels ?? []);
        foreach (var t in autojoin)
            if (t.Key is { } k) _channelKeys[t.Channel] = k;
        foreach (var t in IrcJoin.ParseAll(OpenChannels))
            if (t.Key is { } k) _channelKeys.TryAdd(t.Channel, k);

        _awaitingRejoin.Clear();
        _awaitingRejoin.UnionWith(_rejoin.Keys);
        if (!Context(registered: true).ViaBouncer)
        {
            var skip = autojoin.Select(t => t.Channel).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var targets = _rejoin.Keys
                .Concat(IrcJoin.ParseAll(OpenChannels).Select(t => t.Channel))
                .Where(ch => !skip.Contains(ch))
                .Select(ch => new JoinTarget(ch, _channelKeys.GetValueOrDefault(ch)));
            foreach (string line in IrcJoin.Lines(targets)) c.Send(line);
        }
        _rejoin.Clear();
    }

    /// <summary>Our JOIN to <paramref name="b"/> was confirmed: kept in OpenChannels; after a drop, "de vuelta".</summary>
    private void OnOwnJoin(Buffer b)
    {
        AddOpenChannel(b.Name);
        if (_awaitingRejoin.Remove(b.Name)) AddLine(b, LineKind.System, "", $"de vuelta en {b.Name}");
    }

    /// <summary>We left (part, kick, /close): never rejoined by itself.</summary>
    private void ForgetChannel(string channel)
    {
        _rejoin.Remove(channel);
        _awaitingRejoin.Remove(channel);
        int removed = OpenChannels.RemoveAll(e => SameChannel(e, channel));
        if (removed > 0) ScheduleOpenChannelsSave();
    }

    private void AddOpenChannel(string channel)
    {
        string entry = new JoinTarget(channel, _channelKeys.GetValueOrDefault(channel)).ToString();
        int i = OpenChannels.FindIndex(e => SameChannel(e, channel));
        if (i >= 0)
        {
            if (OpenChannels[i] == entry) return;
            OpenChannels[i] = entry;
        }
        else OpenChannels.Add(entry);
        ScheduleOpenChannelsSave();
    }

    private static bool SameChannel(string entry, string channel) =>
        IrcJoin.Parse(entry) is { } t && string.Equals(t.Channel, channel, StringComparison.OrdinalIgnoreCase);

    /// <summary>"JOIN #a,#b k1,k2" sent by the user: the keys are remembered for the rejoin.</summary>
    private void RememberKeys(IrcMessage join)
    {
        if (join.GetParam(0) is not { } channels || join.GetParam(1) is not { } keys) return;
        var cs = channels.Split(',');
        var ks = keys.Split(',');
        for (int i = 0; i < cs.Length && i < ks.Length; i++)
            if (cs[i].Length > 0 && ks[i].Length > 0) _channelKeys[cs[i]] = ks[i];
    }

    // Several JOINs in a row (autojoin) make one write.
    private void ScheduleOpenChannelsSave()
    {
        if (_openChannelsSaveTimer is not null) return;
        ITimer? timer = null;
        timer = _time.CreateTimer(_ => _uiPost(() =>
        {
            if (timer is null || !ReferenceEquals(timer, _openChannelsSaveTimer)) return;
            FlushOpenChannelsSave();
        }), null, OpenChannelsSaveDelay, Timeout.InfiniteTimeSpan);
        _openChannelsSaveTimer = timer;
    }

    private void FlushOpenChannelsSave()
    {
        if (_openChannelsSaveTimer is null) return;
        _openChannelsSaveTimer.Dispose();
        _openChannelsSaveTimer = null;
        try { _save(_config); }
        catch (Exception ex) { CrashLog.Write("Guardar canales abiertos", ex); }
    }

    // ---- connect commands -------------------------------------------------

    private void RunConnectCommands()
    {
        foreach (string raw in (Entry.ConnectCommands ?? []).ToList())
        {
            string command = raw.Trim();
            if (command.Length == 0 || SendToServicesQuietly(command)) continue;
            ConnectCommandDue?.Invoke(this, command);
        }
    }

    /// <summary>
    /// "/msg NickServ …" or "/raw PRIVMSG NickServ :…": sent without a query buffer, its echo hidden, and only
    /// "enviado a NickServ" shown. False for anything else.
    /// </summary>
    private bool SendToServicesQuietly(string command)
    {
        if (!command.StartsWith('/')) return false;
        var parts = command[1..].Split(' ', 2, StringSplitOptions.TrimEntries);
        string verb = parts[0].ToLowerInvariant();
        string rest = parts.Length > 1 ? parts[1] : "";
        string? target = null, text = null;
        if (verb == "msg")
        {
            var a = rest.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (a.Length == 2) (target, text) = (a[0], a[1]);
        }
        else if (verb is "raw" or "quote" && rest.Length > 0)
        {
            try
            {
                var m = IrcMessageParser.Parse(rest);
                if (m.Command == "PRIVMSG") (target, text) = (m.GetParam(0), m.GetParam(1));
            }
            catch
            {
                return false;
            }
        }
        if (target is null || string.IsNullOrEmpty(text) || target.Contains(',') || !IrcTargets.IsServices(target)) return false;
        _hiddenEchoes.Expect("PRIVMSG", target, text);
        if (SendRaw($"PRIVMSG {target} :{text}"))
            AddLine(ServerBuffer, LineKind.System, "", $"comando de conexión enviado a {target}");
        return true;
    }

    // ---- registration problems --------------------------------------------

    private void OnProblem(IrcProblemEventArgs e)
    {
        bool viaBouncer = Context(registered: false).ViaBouncer;
        if (viaBouncer && e.Kind == IrcProblem.SaslFailed)
        {
            if (_saidBouncerLogin) return;
            _saidBouncerLogin = true;
            StateDetail = ConnectionErrorText.BouncerCredentials;
        }
        AddLine(ServerBuffer, LineKind.System, "", ConnectionErrorText.Sasl(e.Kind, e.Code, viaBouncer));
    }
}
