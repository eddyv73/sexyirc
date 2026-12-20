using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Core.IO;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// DCC: offers from other people ([aceptar] [rechazar] in their query), the one-time IP confirmation, receiving and
// sending files (passive first, active as a fallback) and direct chats in "=nick" buffers.
// UI thread, except the socket work, which runs on the pool and comes back through Post — never PostFor: a transfer
// does not depend on the IRC connection that announced it.
public sealed partial class NetworkSession
{
    // Finished transfers beyond this are forgotten, oldest first.
    private const int MaxKeptTransfers = 200;
    // Notices about refused offers ("no válida", bad name, proxy): at most this many per nick per window; the rest are dropped.
    private const int MaxRefusalNotices = 3;
    private static readonly TimeSpan RefusalWindow = TimeSpan.FromMinutes(1);
    // Lines shown from one direct chat: at most this many per window; the rest are dropped with one notice.
    private const int MaxChatLines = 20;
    private static readonly TimeSpan ChatWindow = TimeSpan.FromSeconds(5);
    private const string ConfirmText = "dcc: la otra persona verá tu dirección ip · [continuar] [cancelar]";
    private readonly Dictionary<string, Queue<DateTimeOffset>> _refusals = new(StringComparer.OrdinalIgnoreCase);

    private readonly DccOptions _dcc;
    private readonly List<DccTransfer> _transfers = [];
    private int _nextDccId;

    public IReadOnlyList<DccTransfer> DccTransfers => _transfers;

    /// <summary>Runs the [aceptar]/[rechazar]/[continuar]/[cancelar]/[usar dcc activo] of a DCC line of this network.</summary>
    public void RunLineAction(LineAction action, int id)
    {
        var t = _transfers.Find(x => x.Id == id);
        bool live = State == SessionState.Connected && !DccBehindProxy;
        // An offer can be acted on while it is unexpired and the network is up; a dropped connection already cancelled it.
        bool open = t is { Incoming: true, State: DccState.Offered } && _time.GetUtcNow() <= t.Expires && live;
        switch (action)
        {
            case LineAction.DccAccept when open:
                if (!_config.DccIpConfirmed)
                {
                    if (t!.ConfirmShown) return;              // its [continuar] [cancelar] is already on screen
                    t.ConfirmShown = true;
                    ActionLine(QueryOf(t), ConfirmText, LineAction.DccContinue, LineAction.DccCancel, t.Id);
                    return;
                }
                Accept(t!);
                return;
            case LineAction.DccContinue when open:
                _config.DccIpConfirmed = true;
                _save(_config);
                Accept(t!);
                return;
            case LineAction.DccContinue when t is { Incoming: false, State: DccState.PendingConfirm } && live:
                _config.DccIpConfirmed = true;
                _save(_config);
                Offer(t);
                return;
            case LineAction.DccActive when t is { Incoming: false, State: DccState.Waiting, Passive: true } && live:
                GoActive(t);
                return;
            case LineAction.DccReject when open:
                t!.State = DccState.Cancelled;
                Retire(t);
                DccLine(t, t.Kind == DccKind.Chat ? $"dcc: rechazaste el chat directo de {t.Nick}" : $"dcc: rechazaste {t.FileName} de {t.Nick}");
                return;
            case LineAction.DccCancel when t is { IsFinished: false } && (t.State != DccState.Offered || open):
                Stop(t);
                DccLine(t, "dcc: cancelado");
                return;
        }
        Notice(t is null ? ActiveOrServer() : QueryOf(t), "dcc: esa oferta ya no está disponible");
    }

    /// <summary>/dcc send: offers the file at <paramref name="typedPath"/> (absolute or "~/…") to <paramref name="nick"/>, passive first.</summary>
    public void DccSend(string nick, string typedPath)
    {
        if (DccUnavailable(nick)) return;
        if (DccFileName.ResolveLocalPath(typedPath, _dcc.HomeFolder) is not { } path)
        {
            DccLine(nick, "dcc: usa una ruta completa (por ejemplo ~/foto.png)");
            return;
        }
        if (SendableFile(nick, path, typedPath) is not { } file) return;
        NewOutgoing(DccKind.Send, nick, DccFileName.ForOffer(path), file.FullName, file.Length);
    }

    /// <summary>/dcc chat: asks <paramref name="nick"/> for a direct chat, passive first.</summary>
    public void DccChat(string nick)
    {
        if (DccUnavailable(nick)) return;
        if (LiveChat(nick) is not null)
        {
            DccLine(nick, $"dcc: ya hay un chat directo con {nick}");
            return;
        }
        NewOutgoing(DccKind.Chat, nick, "", null, 0);
    }

    /// <summary>/dcc list: one line per transfer, oldest first.</summary>
    public IReadOnlyList<string> DccListLines() =>
        _transfers.Count == 0 ? ["dcc: no hay transferencias"] : _transfers.Select(ListRow).ToList();

    /// <summary>/dcc close: ends transfer <paramref name="id"/> (an offer, a transfer or a chat); false when there is none.</summary>
    public bool DccClose(int id)
    {
        if (_transfers.Find(x => x.Id == id) is not { } t) return false;
        if (!t.IsFinished) Stop(t);
        return true;
    }

    /// <summary>
    /// Cancels every offer and transfer (the network is removed or the app closes) and deletes, here and now, the
    /// partial file of each receive still running: the app may exit before the transfer's own cleanup runs.
    /// </summary>
    internal void CloseDcc()
    {
        foreach (var t in _transfers.Where(t => !t.IsFinished))
        {
            Stop(t);
            // Bytes < Size: a receive that already got everything keeps its file even if its end was not shown yet.
            if (t is { Kind: DccKind.Receive, Working: true } && t.Bytes < t.Size) TryDelete(t.LocalPath);
        }
    }

    // The connection is gone: offers die silently (their actions then say "ya no está disponible"), and so do our own
    // passive offers, which need the IRC connection for the answer. Listeners already announced and running transfers go on.
    private void ExpireDccOffers()
    {
        foreach (var t in _transfers.Where(t => !t.IsFinished))
        {
            if (t.State is DccState.Offered or DccState.PendingConfirm)
            {
                t.State = DccState.Cancelled;
                Retire(t);
            }
            else if (t is { Incoming: false, State: DccState.Waiting, Passive: true })
            {
                Stop(t);
                DccLine(t, t.Kind == DccKind.Chat ? $"dcc: chat directo con {t.Nick} cancelado al desconectar"
                    : $"dcc: {t.FileName} a {t.Nick} cancelado al desconectar");
            }
        }
    }

    // A DCC request (not a reply) addressed to us, from someone not ignored, live: what to show in their query.
    private void OnDccRequest(string nick, string args)
    {
        if (DccMessage.IsIgnoredType(args)) return;          // RESUME, ACCEPT…: we never resume
        if (DccBehindProxy)
        {
            Refused(nick, $"dcc: oferta de {nick} ignorada (dcc está desactivado en redes con proxy socks5)");
            return;
        }
        if (!DccMessage.TryParse(args, out var r))
        {
            Refused(nick, $"dcc: oferta no válida de {nick}");
            return;
        }
        var ip = r.Address.IsIPv4MappedToIPv6 ? r.Address.MapToIPv4() : r.Address;
        // A port and a token: the answer to a passive offer of ours. Without a matching one it is ignored, never shown.
        if (r is { Token: not null, Port: > 0 })
        {
            var mine = _transfers.Find(t => t is { Incoming: false, State: DccState.Waiting, Passive: true } && t.Token == r.Token
                                            && SameNick(t.Nick, nick) && (t.Kind == DccKind.Chat) == (r.Type == DccType.Chat));
            if (mine is not null) Answered(mine, ip, r.Port);
            return;
        }
        string name = "";
        if (r.Type == DccType.Send)
        {
            if (DccFileName.Sanitize(r.FileName) is not { } safe)
            {
                Refused(nick, $"dcc: {nick} ofreció un archivo con nombre no válido; se ignoró");
                return;
            }
            name = safe;
        }
        // A passive offer is never connected to, so its address does not matter.
        if ((!r.IsPassive && !AcceptablePeer(ip, r.Port)) || r.Size > _dcc.MaxOfferBytes)
        {
            Refused(nick, $"dcc: oferta no válida de {nick}");
            return;
        }
        if (!HasRoomForOffer(nick)) return;                  // dropped silently: a flood must not fill the screen

        var t = new DccTransfer
        {
            Id = ++_nextDccId,
            Kind = r.Type == DccType.Send ? DccKind.Receive : DccKind.Chat,
            Incoming = true,
            Nick = nick,
            FileName = name,
            Size = r.Size,
            State = DccState.Offered,
            Passive = r.IsPassive,
            Token = r.Token,
            Peer = r.IsPassive ? null : new IPEndPoint(ip, r.Port),
            Expires = _time.GetUtcNow() + _dcc.OfferLifetime,
        };
        Keep(t);
        string text = t.Kind == DccKind.Chat
            ? $"dcc: {nick} quiere un chat directo · [aceptar] [rechazar]"
            : $"dcc: {nick} ofrece {name} ({DccText.Size(t.Size)}) · [aceptar] [rechazar]";
        ActionLine(QueryOf(t), text, LineAction.DccAccept, LineAction.DccReject, t.Id);
    }

    // Not one we refuse to connect to: no local services, not one of our own addresses.
    private bool AcceptablePeer(IPAddress ip, int port) =>
        DccAddress.IsAcceptablePeer(ip, port, _dcc.AllowLoopbackPeers) && (IPAddress.IsLoopback(ip) || !_dcc.IsOwnAddress(ip));

    // Expired offers stop counting (and become Cancelled); then at most MaxPendingOffers, and MaxPendingPerNick per nick.
    private bool HasRoomForOffer(string nick)
    {
        var now = _time.GetUtcNow();
        foreach (var t in _transfers.Where(t => t is { Incoming: true, State: DccState.Offered } && now > t.Expires))
        {
            t.State = DccState.Cancelled;
            Retire(t);
        }
        var pending = _transfers.Where(t => t is { Incoming: true, State: DccState.Offered }).ToList();
        return pending.Count < _dcc.MaxPendingOffers && pending.Count(t => SameNick(t.Nick, nick)) < _dcc.MaxPendingPerNick;
    }

    // A refused offer is told at most MaxRefusalNotices times per nick per minute; the rest are dropped without opening a query.
    private void Refused(string nick, string text)
    {
        var now = _time.GetUtcNow();
        foreach (var key in _refusals.Keys.ToList())
        {
            var q = _refusals[key];
            while (q.Count > 0 && now - q.Peek() >= RefusalWindow) q.Dequeue();
            if (q.Count == 0) _refusals.Remove(key);
        }
        if (!_refusals.TryGetValue(nick, out var mine)) _refusals[nick] = mine = new Queue<DateTimeOffset>();
        if (mine.Count >= MaxRefusalNotices) return;
        mine.Enqueue(now);
        DccLine(nick, text);
    }

    private void Keep(DccTransfer t)
    {
        while (_transfers.Count >= MaxKeptTransfers && _transfers.FindIndex(x => x is { IsFinished: true, Working: false }) is var i and >= 0)
        {
            _transfers[i].Cancel.Dispose();
            _transfers.RemoveAt(i);
        }
        _transfers.Add(t);
    }

    // Ends a transfer that is not finished: its socket work is cancelled and everything it holds is released.
    private static void Stop(DccTransfer t)
    {
        t.State = DccState.Cancelled;
        t.Cancel.Cancel();
        Retire(t);
    }

    // A finished transfer frees its timer, listener and chat connection, and its CancellationTokenSource unless its
    // socket work still runs (the work's end does it then).
    private static void Retire(DccTransfer t)
    {
        t.Expiry?.Dispose();
        t.Expiry = null;
        t.Listener?.Dispose();
        t.Listener = null;
        if (t.Chat is { } chat)
        {
            t.Chat = null;
            _ = chat.DisposeAsync().AsTask();
        }
        if (!t.Working) t.Cancel.Dispose();
    }

    // ---- receiving ---------------------------------------------------------

    // Accepting a file: checks the space, creates the file (never overwriting) and starts the socket work.
    private void Accept(DccTransfer t)
    {
        if (_client is not { } client) return;
        if (t.Kind == DccKind.Chat)
        {
            AcceptChat(t, client);
            return;
        }
        IPAddress? announce = null;
        if (t.Passive)
        {
            if (!_dcc.CanListen)
            {
                DccLine(t, NoListenText(t.Nick));
                return;
            }
            // Only a passive offer makes us announce an address (we listen, they connect).
            announce = Announce(client);
            if (announce is null)
            {
                DccLine(t, "dcc: no sé qué ip anunciar · usa /dcc ip dirección");
                return;
            }
        }
        string folder = _dcc.DownloadFolder;
        if (_dcc.FreeSpace(folder) is { } free && free < t.Size)
        {
            DccLine(t, $"dcc: no hay espacio para {t.FileName} ({DccText.Size(t.Size)})");
            return;
        }

        FileStream file;
        DccListener? listener = null;
        try
        {
            OwnerOnly.CreateDirectory(folder);
            string path = Path.GetFullPath(DccFileName.FreePath(folder, t.FileName));
            var options = new FileStreamOptions
            {
                // Share.Delete: closing the app can delete a partial file while the transfer still holds it (Windows).
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Delete, Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly.FileMode;
            file = new FileStream(path, options);
            t.LocalPath = path;
        }
        catch (Exception e)
        {
            DccFailed(t, e.Message);
            return;
        }
        if (announce is not null)
        {
            try
            {
                listener = DccListener.Start(_dcc.BindAddress ?? BindFor(announce));
                client.SendCtcp(t.Nick, "DCC", DccMessage.FormatSend(t.FileName, announce, listener.Port, t.Size, t.Token));
            }
            catch (Exception e)
            {
                listener?.Dispose();
                file.Dispose();
                TryDelete(t.LocalPath);
                DccFailed(t, e.Message);
                return;
            }
        }
        t.State = listener is null ? DccState.Connecting : DccState.Waiting;
        t.Working = true;
        DccLine(t, $"dcc: recibiendo {t.FileName} de {t.Nick}…");
        _ = Task.Run(() => ReceiveAsync(t, file, listener));
    }

    // "IP para DCC", else the address of the IRC connection, else the gateway interface's; null when none is known.
    private IPAddress? Announce(IrcClient client) => DccAddress.Choose(_config.DccIp, client.LocalAddress, _dcc.GatewayAddress);

    // An address typed in "IP para DCC" may be the router's (NAT): listen on every interface then.
    private IPAddress BindFor(IPAddress announce) =>
        DccAddress.Choose(_config.DccIp, null, () => null) is null ? announce
        : announce.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;

    // Pool thread. Never throws; the outcome goes to the UI thread.
    private async Task ReceiveAsync(DccTransfer t, FileStream file, DccListener? listener)
    {
        var ct = t.Cancel.Token;
        bool ok = false;
        string? error = null;
        try
        {
            using var socket = listener is not null
                ? await listener.AcceptOneAsync(_time, _dcc.ListenTimeout, ct)
                : await DccStreams.ConnectAsync(t.Peer!, _time, _dcc.ConnectTimeout, ct);
            Post(() =>
            {
                if (t.State is DccState.Waiting or DccState.Connecting) t.State = DccState.Running;
            });
            await using var net = new NetworkStream(socket, ownsSocket: false);
            await DccStreams.ReceiveFileAsync(net, file, t.Size, t.Report, _time, _dcc.IdleTimeout, ct);
            ok = true;
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        finally
        {
            listener?.Dispose();
        }
        try
        {
            await file.DisposeAsync();
        }
        catch (Exception e)
        {
            ok = false;
            error ??= e.Message;
        }
        if (!ok) TryDelete(t.LocalPath);
        Post(() => Finish(t, ok, error));
    }

    // The socket work of a file transfer ended (UI thread).
    private void Finish(DccTransfer t, bool ok, string? error)
    {
        t.Working = false;
        if (t.State == DccState.Cancelled)                    // the user, or a removed network, already ended it
        {
            Retire(t);
            return;
        }
        if (!ok)
        {
            DccFailed(t, error ?? "error desconocido");
            return;
        }
        t.State = DccState.Done;
        Retire(t);
        DccLine(t, t.Kind == DccKind.Send
            ? $"dcc: {t.FileName} enviado a {t.Nick} ({DccText.Size(t.Size)})"
            : $"dcc: {t.FileName} recibido de {t.Nick} ({DccText.Size(t.Size)}) · {t.LocalPath}");
    }

    private void DccFailed(DccTransfer t, string message)
    {
        t.State = DccState.Failed;
        Retire(t);
        DccLine(t, t.Kind switch
        {
            DccKind.Send => $"dcc: falló {t.FileName} a {t.Nick}: {message}",
            DccKind.Chat => $"dcc: falló el chat con {t.Nick}: {message}",
            _ => $"dcc: falló {t.FileName} de {t.Nick}: {message}",
        });
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- sending -----------------------------------------------------------

    // DCC needs a live IRC connection (the offer travels over it) and no proxy (it would show the real IP).
    private bool DccUnavailable(string nick)
    {
        if (DccBehindProxy)
        {
            DccLine(nick, "dcc está desactivado en esta red porque usa proxy socks5");
            return true;
        }
        return !TryClient(out _);
    }

    // A regular, non-empty file the user named; a symlink is followed once here, so the file sent is the one checked now.
    private FileInfo? SendableFile(string nick, string path, string typed)
    {
        try
        {
            if (Directory.Exists(path))
            {
                DccLine(nick, $"dcc: {typed} es una carpeta");
                return null;
            }
            var file = new FileInfo(path);
            if (file.LinkTarget is not null && file.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                file = new FileInfo(target.FullName);
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.Directory))
            {
                DccLine(nick, $"dcc: no existe {typed}");
                return null;
            }
            // Size 0 also refuses character devices and pipes (their reported size is 0): this check is the device/FIFO
            // guard, so opening the file later never blocks on a pipe or reads an endless device.
            if (file.Length <= 0)
            {
                DccLine(nick, $"dcc: {typed} está vacío");
                return null;
            }
            return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            DccLine(nick, $"dcc: no se puede leer {typed}");
            return null;
        }
    }

    // A new outgoing send or chat: its 5-minute expiry starts now, before the IP confirmation if that is still missing.
    private void NewOutgoing(DccKind kind, string nick, string name, string? path, long size)
    {
        var t = new DccTransfer
        {
            Id = ++_nextDccId,
            Kind = kind,
            Nick = nick,
            FileName = name,
            LocalPath = path,
            Size = size,
            Passive = true,
            Token = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture),
            Expires = _time.GetUtcNow() + _dcc.OfferLifetime,
            State = DccState.PendingConfirm,
        };
        Keep(t);
        t.Expiry = _time.CreateTimer(_ => Post(() => OfferExpired(t)), null, _dcc.OfferLifetime, Timeout.InfiniteTimeSpan);
        if (!_config.DccIpConfirmed)
        {
            t.ConfirmShown = true;
            ActionLine(QueryOf(t), ConfirmText, LineAction.DccContinue, LineAction.DccCancel, t.Id);
            return;
        }
        Offer(t);
    }

    // Unconfirmed: dropped silently. Still waiting for a passive answer: nobody answered.
    private void OfferExpired(DccTransfer t)
    {
        if (t.State == DccState.PendingConfirm)
        {
            t.State = DccState.Cancelled;
            Retire(t);
        }
        else if (t is { Incoming: false, State: DccState.Waiting, Passive: true })
        {
            t.State = DccState.Failed;
            Retire(t);
            DccLine(t, t.Kind == DccKind.Chat ? $"dcc: {t.Nick} no respondió al chat directo" : $"dcc: {t.Nick} no respondió a {t.FileName}");
        }
    }

    // The passive offer: our address, port 0 and the token; the other side listens and answers with its port.
    private void Offer(DccTransfer t)
    {
        if (_client is not { } client) return;
        if (Announce(client) is not { } ip)
        {
            t.State = DccState.Cancelled;
            Retire(t);
            DccLine(t, "dcc: no sé qué ip anunciar · usa /dcc ip dirección");
            return;
        }
        t.State = DccState.Waiting;
        try
        {
            client.SendCtcp(t.Nick, "DCC", t.Kind == DccKind.Chat
                ? DccMessage.FormatChat(ip, 0, t.Token)
                : DccMessage.FormatSend(t.FileName, ip, 0, t.Size, t.Token));
        }
        catch (Exception e)
        {
            DccFailed(t, e.Message);
            return;
        }
        if (!_dcc.CanListen)
        {
            QueryOf(t).Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", t.Kind == DccKind.Chat
                    ? $"dcc: chat directo pedido a {t.Nick} · [cancelar]"
                    : $"dcc: ofreciendo {t.FileName} ({DccText.Size(t.Size)}) a {t.Nick} · [cancelar]",
                IsSelf: false, IsHistory: false, IsMention: false, Action: LineAction.DccCancel, ActionId: t.Id));
            return;
        }
        ActionLine(QueryOf(t), t.Kind == DccKind.Chat
                ? $"dcc: chat directo pedido a {t.Nick} · [usar dcc activo] [cancelar]"
                : $"dcc: ofreciendo {t.FileName} ({DccText.Size(t.Size)}) a {t.Nick} · [usar dcc activo] [cancelar]",
            LineAction.DccActive, LineAction.DccCancel, t.Id);
    }

    // [usar dcc activo]: we stop waiting for a passive answer, listen and announce our port.
    private void GoActive(DccTransfer t)
    {
        if (_client is not { } client) return;
        if (!_dcc.CanListen)
        {
            DccLine(t, NoListenText(t.Nick));
            return;
        }
        if (Announce(client) is not { } ip)
        {
            DccLine(t, "dcc: no sé qué ip anunciar · usa /dcc ip dirección");
            return;
        }
        DccListener? listener = null;
        try
        {
            listener = DccListener.Start(_dcc.BindAddress ?? BindFor(ip));
            client.SendCtcp(t.Nick, "DCC", t.Kind == DccKind.Chat
                ? DccMessage.FormatChat(ip, listener.Port, null)
                : DccMessage.FormatSend(t.FileName, ip, listener.Port, t.Size, null));
        }
        catch (Exception e)
        {
            listener?.Dispose();
            DccFailed(t, e.Message);
            return;
        }
        t.Passive = false;                                    // a late passive answer no longer matches
        t.Expiry?.Dispose();
        t.Expiry = null;                                      // the listener has its own 120 s
        t.Listener = listener;
        DccLine(t, t.Kind == DccKind.Chat
            ? $"dcc: esperando que {t.Nick} acepte el chat directo (dcc activo)"
            : $"dcc: esperando que {t.Nick} acepte {t.FileName} (dcc activo)");
        Run(t, listener.AcceptOneAsync(_time, _dcc.ListenTimeout, t.Cancel.Token));
    }

    // The answer to our passive offer: we connect to the port it gives.
    private void Answered(DccTransfer t, IPAddress ip, int port)
    {
        if (!AcceptablePeer(ip, port))
        {
            DccFailed(t, "dirección no válida");
            return;
        }
        t.Peer = new IPEndPoint(ip, port);
        t.State = DccState.Connecting;
        t.Expiry?.Dispose();
        t.Expiry = null;
        Run(t, DccStreams.ConnectAsync(t.Peer, _time, _dcc.ConnectTimeout, t.Cancel.Token));
    }

    // Starts the socket work of an outgoing send or of any chat. connecting was started on the UI thread, so its
    // timeout timer exists before this returns.
    private void Run(DccTransfer t, Task<Socket> connecting)
    {
        t.Working = true;
        _ = Task.Run(() => t.Kind == DccKind.Chat ? ConnectChatAsync(t, connecting) : SendAsync(t, connecting));
    }

    // Pool thread. Never throws; the outcome goes to the UI thread. Only t.LocalPath, the file the user named, is read.
    private async Task SendAsync(DccTransfer t, Task<Socket> connecting)
    {
        var ct = t.Cancel.Token;
        bool ok = false;
        string? error = null;
        try
        {
            using var socket = await connecting;
            Post(() =>
            {
                if (t.State is DccState.Waiting or DccState.Connecting) t.State = DccState.Running;
            });
            await using var net = new NetworkStream(socket, ownsSocket: false);
            var options = new FileStreamOptions
            {
                Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.Asynchronous,
            };
            await using var file = new FileStream(t.LocalPath!, options);
            await DccStreams.SendFileAsync(net, file, t.Size, t.Report, _time, _dcc.IdleTimeout, ct);
            ok = true;
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        Post(() => Finish(t, ok, error));
    }

    // ---- direct chat ---------------------------------------------------------

    // [aceptar] on someone's chat: we connect to them, or (passive) listen and answer with our port and their token.
    private void AcceptChat(DccTransfer t, IrcClient client)
    {
        if (!t.Passive)
        {
            t.State = DccState.Connecting;
            Run(t, DccStreams.ConnectAsync(t.Peer!, _time, _dcc.ConnectTimeout, t.Cancel.Token));
            return;
        }
        if (!_dcc.CanListen)
        {
            DccLine(t, NoListenText(t.Nick));
            return;
        }
        if (Announce(client) is not { } ip)
        {
            DccLine(t, "dcc: no sé qué ip anunciar · usa /dcc ip dirección");
            return;
        }
        DccListener? listener = null;
        try
        {
            listener = DccListener.Start(_dcc.BindAddress ?? BindFor(ip));
            client.SendCtcp(t.Nick, "DCC", DccMessage.FormatChat(ip, listener.Port, t.Token));
        }
        catch (Exception e)
        {
            listener?.Dispose();
            DccFailed(t, e.Message);
            return;
        }
        t.State = DccState.Waiting;
        t.Listener = listener;
        Run(t, listener.AcceptOneAsync(_time, _dcc.ListenTimeout, t.Cancel.Token));
    }

    // Pool thread. Never throws.
    private async Task ConnectChatAsync(DccTransfer t, Task<Socket> connecting)
    {
        Socket? socket = null;
        string? error = null;
        try
        {
            socket = await connecting;
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        Post(() => ChatConnected(t, socket, error));
    }

    // UI thread: the chat's socket (or why there is none). Opens "=nick" and starts reading.
    private void ChatConnected(DccTransfer t, Socket? socket, string? error)
    {
        t.Working = false;
        t.Listener = null;                                    // AcceptOneAsync already closed it
        if (t.State == DccState.Cancelled)
        {
            socket?.Dispose();
            Retire(t);
            return;
        }
        if (socket is null)
        {
            DccFailed(t, error ?? "error desconocido");
            return;
        }
        foreach (var old in _transfers.Where(x => !ReferenceEquals(x, t) && x.Chat is not null && SameNick(x.Nick, t.Nick)))
            Stop(old);                                        // one live chat per nick: "=nick" talks to the newest
        var flood = new ChatFlood(_time);
        t.State = DccState.Running;
        t.Chat = new DccChatConnection(socket,
            line =>
            {
                // Read loop (pool thread): a flood is cut here, before it reaches the UI queue.
                if (flood.Allow(out bool tell)) Post(() => ChatLine(t, line));
                else if (tell) Post(() => ChatNotice(t, $"dcc: demasiadas líneas de {t.Nick}; se omitieron algunas"));
            },
            reason => Post(() => ChatClosed(t, reason)),
            () =>
            {
                // Same thread and window as the lines: one notice per window, however many lines are cut.
                if (flood.CutNotice()) Post(() => ChatNotice(t, $"dcc: línea demasiado larga de {t.Nick}; se cortó"));
            });
        Notice(ChatBuffer(t), $"dcc: chat directo con {t.Nick} conectado");
        t.Chat.Start();
    }

    private void ChatLine(DccTransfer t, string raw)
    {
        if (t is not { State: DccState.Running, Chat: not null }) return;   // nothing after a close
        var kind = LineKind.Message;
        string body = raw;
        if (raw.StartsWith('\u0001'))
        {
            const string action = "\u0001ACTION";
            if (raw is "\u0001ACTION\u0001" or action) body = "";                    // an empty /me
            else if (raw.StartsWith(action + " ", StringComparison.Ordinal)) body = raw[(action.Length + 1)..].TrimEnd('\u0001');
            else return;                                      // another CTCP inside a chat: nothing to show
            kind = LineKind.Action;
        }
        string text = ChatText(body);
        string plain = IrcFormatting.StripCodes(text);
        bool mention = Buffer.IsMention(plain, Nick) || HighlightWords.Matches(HighlightSnapshot, plain);
        ChatBuffer(t).Add(new BufferLine(_time.GetUtcNow(), kind, t.Nick, plain, IsSelf: false, IsHistory: false, mention,
            Formatted: plain == text ? null : text));
    }

    // A remote chat line keeps only printable text, tabs and the mIRC formatting codes (shown or stripped exactly as on
    // IRC); every other C0 control (NUL, CR, BEL, stray \u0001…) is dropped.
    private static string ChatText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (c >= ' ' || c == '\t' || c is '\u0002' or '\u0003' or '\u000F' or '\u0016' or '\u001D' or '\u001E' or '\u001F')
                sb.Append(c);
        return sb.ToString();
    }

    private void ChatNotice(DccTransfer t, string text)
    {
        if (t is { State: DccState.Running, Chat: not null }) Notice(ChatBuffer(t), text);
    }

    // The read loop ended: the other side closed or the connection failed. A chat we closed says nothing more.
    private void ChatClosed(DccTransfer t, string? error)
    {
        if (t.IsFinished) return;
        t.State = error is null ? DccState.Done : DccState.Failed;
        Retire(t);
        Notice(ChatBuffer(t), error is null ? $"dcc: {t.Nick} cerró el chat directo" : $"dcc: falló el chat con {t.Nick}: {error}");
    }

    // Send/SendAction in a "=nick" buffer: over the chat connection, never over IRC (it works while IRC is down).
    private void SendChat(Buffer b, string text, bool action)
    {
        string nick = b.Name[1..];
        if (LiveChat(nick) is not { Chat: { } chat })
        {
            Notice(b, $"dcc: el chat directo con {nick} no está conectado");
            return;
        }
        int cut = text.AsSpan().IndexOfAny('\r', '\n', '\0');
        if (cut >= 0) text = text[..cut];
        _ = SendChatLineAsync(chat, action ? $"\u0001ACTION {text}\u0001" : text);
        AddLine(b, action ? LineKind.Action : LineKind.Message, Nick, text, self: true);
    }

    private static async Task SendChatLineAsync(DccChatConnection chat, string line)
    {
        try
        {
            await chat.SendLineAsync(line);
        }
        catch (Exception)
        {
            // The connection is closing: its read loop reports it.
        }
    }

    // Closing "=nick" ends its chat, and any chat with that nick still waiting or connecting (it would reopen the buffer).
    private void CloseChatOf(Buffer b)
    {
        foreach (var t in _transfers.Where(t => t is { Kind: DccKind.Chat, State: DccState.Waiting or DccState.Connecting or DccState.Running }
                                                && SameNick(t.Nick, b.Name[1..])))
            Stop(t);
    }

    private DccTransfer? LiveChat(string nick) =>
        _transfers.FindLast(t => t is { Kind: DccKind.Chat, State: DccState.Running, Chat: not null } && SameNick(t.Nick, nick));

    private Buffer ChatBuffer(DccTransfer t) => GetOrAdd("=" + t.Nick, BufferKind.Query);

    /// <summary>Counts the lines of one chat in fixed windows; only the read loop calls it.</summary>
    private sealed class ChatFlood(TimeProvider time)
    {
        private long _start = time.GetTimestamp();
        private int _count;
        private bool _told;
        private bool _cutTold;

        // True: show the line. tell: the first line dropped in this window.
        public bool Allow(out bool tell)
        {
            NextWindow();
            tell = false;
            if (++_count <= MaxChatLines) return true;
            tell = !_told;
            _told = true;
            return false;
        }

        // True for the first cut line of this window: its "se cortó" notice is shown, later ones are not.
        public bool CutNotice()
        {
            NextWindow();
            if (_cutTold) return false;
            _cutTold = true;
            return true;
        }

        private void NextWindow()
        {
            if (time.GetElapsedTime(_start) < ChatWindow) return;
            _start = time.GetTimestamp();
            _count = 0;
            _told = false;
            _cutTold = false;
        }
    }

    // ---- lines -----------------------------------------------------------

    private static string ListRow(DccTransfer t)
    {
        string who = t.Kind switch
        {
            DccKind.Receive => $"recibir de {t.Nick}",
            DccKind.Send => $"enviar a {t.Nick}",
            _ => $"chat con {t.Nick}",
        };
        string state = t.State switch
        {
            DccState.Offered => "ofrecido",
            DccState.PendingConfirm => "por confirmar",
            DccState.Waiting => "esperando",
            DccState.Connecting => "conectando",
            DccState.Running => t.Kind switch { DccKind.Receive => "recibiendo", DccKind.Send => "enviando", _ => "conectado" },
            DccState.Done => "terminado",
            DccState.Failed => "falló",
            _ => "cancelado",
        };
        string id = t.Id.ToString(CultureInfo.InvariantCulture);
        if (t.Kind == DccKind.Chat) return $"#{id} {who} · {state}";
        long bytes = t.Bytes;
        string percent = (t.Size > 0 ? bytes * 100 / t.Size : 0).ToString(CultureInfo.InvariantCulture);
        return $"#{id} {who} · {t.FileName} · {DccText.Size(bytes)} de {DccText.Size(t.Size)} ({percent}%) · {state}";
    }

    private Buffer QueryOf(DccTransfer t) => GetOrAdd(t.Nick, BufferKind.Query);

    private void DccLine(DccTransfer t, string text) => DccLine(t.Nick, text);

    private void DccLine(string nick, string text) => Notice(GetOrAdd(nick, BufferKind.Query), text);

    // DCC lines quote the other person (file names): never any link in them.
    private void Notice(Buffer b, string text) =>
        b.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", IrcFormatting.StripCodes(text), IsSelf: false, IsHistory: false,
            IsMention: false, NoLinks: true));

    // The Mac App Store build cannot open a listening port (no incoming-connection entitlement).
    private static string NoListenText(string nick) =>
        $"dcc: esta versión no puede abrir puertos para dcc pasivo · pide a {nick} que lo envíe en modo normal (activo)";

    // A system line whose last two "[…]" run a1 and a2 on transfer id; only the app makes these.
    private void ActionLine(Buffer b, string text, LineAction a1, LineAction a2, int id) =>
        b.Add(new BufferLine(_time.GetUtcNow(), LineKind.System, "", text, IsSelf: false, IsHistory: false, IsMention: false,
            Action: a1, Action2: a2, ActionId: id));
}
