using SexyIRC.App.Model.Dcc;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>
/// Interprets what the user types in the prompt for the active buffer: plain text or a /command. Errors and help are
/// written to the buffer as <see cref="LineKind.System"/> lines. UI-free; call on the UI thread.
/// </summary>
public sealed partial class CommandProcessor
{
    private readonly SessionManager _sessions;

    /// <summary>/list asked for the channel list of a network: the UI shows (or focuses) its panel.</summary>
    public event EventHandler<(NetworkSession Session, ChannelListing Listing)>? ChannelListRequested;
    public event EventHandler<(NetworkSession Session, Buffer Channel, BanListing Listing)>? BanListRequested;
    private readonly PasteQueue _paste;
    private readonly HashSet<NetworkSession> _watchedForPaste = [];

    public CommandProcessor(SessionManager sessions, PasteQueue? paste = null)
    {
        _sessions = sessions;
        _paste = paste ?? new PasteQueue(sessions.Time, sessions.Post);
    }

    /// <summary>
    /// Pasted text: 2 to <see cref="PastePolicy.MaxLines"/> lines go out as plain text (never as commands) to <paramref name="active"/>,
    /// one every <see cref="PasteQueue.Interval"/>; more are cancelled with a notice; one line is left to the caller to insert.
    /// </summary>
    public PasteDecision Paste(Buffer active, string clipboardText)
    {
        var decision = PastePolicy.Decide(clipboardText);
        var session = _sessions.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, active) || s.Buffers.Contains(active));
        if (decision.Kind == PasteKind.Insert) return decision;
        if (decision.Kind == PasteKind.Cancel) { Say(active, decision.Notice!); return decision; }
        if (session is null) { Say(active, "no hay una red para este buffer"); return decision; }
        if (active.Kind == BufferKind.Server)
        {
            Say(active, "Este es el buffer del servidor. Usa /join #canal para entrar a un canal.");
            return decision;
        }
        // Nothing to queue: one notice now instead of lines dropped silently later.
        if (session.State != SessionState.Connected && !active.IsDccChat) { Say(active, "No conectado."); return decision; }
        if (active.Kind == BufferKind.Channel && !active.IsJoined)
        {
            Say(active, $"no estás en {active.Name} · /join {active.Name} para volver");
            return decision;
        }
        // A dropped connection ends the paste: what is still queued would otherwise go out after a reconnect.
        if (_watchedForPaste.Add(session))
            session.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NetworkSession.State) && session.State != SessionState.Connected) _paste.Cancel(session);
            };
        _paste.Enqueue(decision.Lines.Select<string, Action>(line => () =>
        {
            // Closed or left in the meantime: skip quietly instead of one notice per line.
            if ((session.State != SessionState.Connected && !active.IsDccChat) || !session.Buffers.Contains(active)) return;
            if (active.Kind == BufferKind.Channel && !active.IsJoined) return;
            session.Send(active, line);
        }), active.IsDccChat ? active : session);              // a DCC chat paste does not depend on IRC: not cancelled with it
        return decision;
    }

    public void Execute(Buffer active, string input)
    {
        var text = input.Trim();
        if (text.Length == 0) return;
        var session = _sessions.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, active) || s.Buffers.Contains(active));
        if (session is null) return;

        if (!text.StartsWith('/') || text.StartsWith("//", StringComparison.Ordinal))
        {
            if (text.StartsWith("//", StringComparison.Ordinal)) text = text[1..];
            if (active.Kind == BufferKind.Server)
                Say(active, "Este es el buffer del servidor. Usa /join #canal para entrar a un canal.");
            else
                session.Send(active, text);
            return;
        }

        var parts = text[1..].Split(' ', 2, StringSplitOptions.TrimEntries);
        var verb = parts[0].ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1] : "";

        if (CommandCatalog.Find(verb) is not { } info)
        {
            if (_sessions.Scripts?.TryRunCommand(verb, rest, active) == true) return;
            Say(active, $"Comando desconocido: /{verb}. Usa /help.");
            return;
        }
        verb = info.Name;
        if (verb == "help") { Help(active, rest); return; }
        // /quit also stops a network that is down but keeps retrying by itself (as the tree's "Desconectar").
        // A DCC chat ("=nick") does not need IRC: /me and /say go over its own connection.
        if (session.State != SessionState.Connected && info.NeedsConnection && !(verb == "quit" && session.OffersDisconnect)
            && !(active.IsDccChat && verb is "me" or "say"))
        {
            Say(active, "No conectado.");
            return;
        }

        switch (verb)
        {
            case "join":
                if (rest.Length == 0) Usage(active, info);
                else session.SendRaw($"JOIN {rest}");
                break;
            case "part":
                {
                    var channel = rest.Length > 0 ? rest : active.Kind == BufferKind.Channel ? active.Name : "";
                    if (channel.Length == 0) Usage(active, info);
                    else session.SendRaw($"PART {channel}");
                    break;
                }
            case "nick":
                if (rest.Length == 0) Usage(active, info);
                else session.SendRaw($"NICK {rest.Split(' ')[0]}");
                break;
            case "msg":
                {
                    var a = rest.Split(' ', 2, StringSplitOptions.TrimEntries);
                    if (a.Length < 2 || a[1].Length == 0) Usage(active, info);
                    else if (a[0].Contains(',')) OneTarget(active, info);
                    else if (!IrcTargets.IsValidTarget(a[0])) Say(active, $"destino no válido: {a[0]}");
                    else if (IsChannelName(a[0])) session.SendTo(a[0], a[1]);
                    else session.Send(session.OpenQuery(a[0]), a[1]);
                    break;
                }
            case "query":
                {
                    var a = rest.Split(' ', 2, StringSplitOptions.TrimEntries);
                    if (a[0].Length == 0) { Usage(active, info); break; }
                    if (a[0].Contains(',')) { OneTarget(active, info); break; }
                    if (!IrcTargets.IsValidTarget(a[0])) { Say(active, $"destino no válido: {a[0]}"); break; }
                    var query = session.OpenQuery(a[0]);
                    _sessions.Active = query;
                    if (a.Length > 1 && a[1].Length > 0) session.Send(query, a[1]);
                    break;
                }
            case "me":
                if (active.Kind == BufferKind.Server) Say(active, "/me solo funciona en un canal o privado.");
                else if (rest.Length == 0) Usage(active, info);
                else session.SendAction(active, rest);
                break;
            case "raw":
                if (rest.Length == 0) Usage(active, info);
                else session.SendRaw(rest);
                break;
            case "topic":
                if (active.Kind != BufferKind.Channel) Say(active, "/topic solo funciona en un canal.");
                else if (rest.Length == 0) Say(active, string.IsNullOrEmpty(active.Topic) ? "Sin tema." : $"Tema: {active.Topic}");
                else session.SendRaw($"TOPIC {active.Name} :{rest}");
                break;
            case "quit":
                _ = _sessions.DisconnectAsync(session, rest.Length > 0 ? rest : null);
                break;
            case "connect":
                if (!ConnectCommand.TryParse(rest, out var request, out var connectError))
                {
                    if (connectError is null) Usage(active, info);
                    else Say(active, connectError);
                }
                else _ = _sessions.ConnectTemporaryAsync(request);
                break;
            case "say":
                if (active.Kind == BufferKind.Server) Say(active, "/say solo funciona en un canal o privado");
                else if (rest.Length == 0) Usage(active, info);
                else session.Send(active, rest);
                break;
            case "notice":
                {
                    var a = rest.Split(' ', 2, StringSplitOptions.TrimEntries);
                    if (a.Length < 2 || a[1].Length == 0) Usage(active, info);
                    else if (a[0].Contains(',')) OneTarget(active, info);
                    else session.SendNotice(a[0], a[1]);
                    break;
                }
            case "ctcp":
                {
                    var a = rest.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (a.Length < 2) { Usage(active, info); break; }
                    if (a[0].Contains(',')) { OneTarget(active, info); break; }
                    var command = a[1].ToUpperInvariant();
                    var args = a.Length > 2 ? a[2] : null;
                    if (command == "PING" && args is null) args = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                    session.SendCtcp(a[0], command, args);
                    break;
                }
            case "whois":
                if (rest.Length == 0) Usage(active, info);
                else session.SendRaw($"WHOIS {rest.Split(' ')[0]}");
                break;
            case "names":
                {
                    var channel = rest.Length > 0 ? rest.Split(' ')[0] : active.Kind == BufferKind.Channel ? active.Name : "";
                    if (channel.Length == 0) Usage(active, info);
                    else session.RequestNames(channel);
                    break;
                }
            case "list":
                {
                    var listing = session.RequestList(rest);
                    if (listing.Loading) ChannelListRequested?.Invoke(this, (session, listing));   // not loading: there was no client
                    break;
                }
            case "banlist":
                {
                    var name = rest.Length > 0 ? rest.Split(' ')[0] : active.Kind == BufferKind.Channel ? active.Name : "";
                    if (name.Length == 0) { Usage(active, info); break; }
                    if (session.FindBuffer(name) is not { Kind: BufferKind.Channel } channel)
                    {
                        Say(active, $"no estás en {name} · /join {name} para volver");
                        break;
                    }
                    var listing = session.RequestBanList(channel);
                    if (listing.Loading) BanListRequested?.Invoke(this, (session, channel, listing));   // not loading: there was no client
                    break;
                }
            case "close":
                if (active.Kind == BufferKind.Server) Say(active, "el buffer del servidor no se cierra");
                else _sessions.Close(active);
                break;
            case "clear":
                active.Clear();
                break;
            case "mode" or "op" or "deop" or "voice" or "devoice" or "kick" or "ban" or "unban" or "kickban" or "invite":
                Operator(session, active, info, rest);
                break;
            case "away":
                session.SendRaw($"AWAY :{(rest.Length > 0 ? rest : "ausente")}");
                break;
            case "back":
                session.SendRaw("AWAY");
                break;
            case "ignore":
                if (rest.Length == 0)
                    Say(active, session.Ignores.Count == 0 ? "no ignoras a nadie" : $"ignorados: {string.Join(" · ", session.Ignores)}");
                else
                {
                    var mask = IgnoreMasks.Normalize(rest.Split(' ')[0]);
                    Say(active, session.AddIgnore(mask) ? $"ignorando {mask}" : $"ya ignoras {mask}");
                }
                break;
            case "highlight":
                {
                    var hl = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var sub = hl.Length > 0 ? hl[0].ToLowerInvariant() : "";
                    var word = hl.Length > 1 ? HighlightWords.Normalize(hl[1]) : null;
                    if (sub == "list" && hl.Length == 1)
                        Say(active, _sessions.Highlights.Count == 0 ? "no hay palabras resaltadas" : $"palabras resaltadas: {string.Join(" · ", _sessions.Highlights)}");
                    else if (sub == "add" && word is not null)
                        Say(active, _sessions.AddHighlight(word) ? $"palabra resaltada: {word}" : $"ya resaltas {word}");
                    else if (sub == "del" && word is not null)
                        Say(active, _sessions.RemoveHighlight(word) ? $"ya no resaltas {word}" : $"no resaltabas {word}");
                    else Usage(active, info);
                }
                break;
            case "notify":
                {
                    var nf = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var sub = nf.Length > 0 ? nf[0].ToLowerInvariant() : "";
                    var nick = nf.Length > 1 ? nf[1].Split(' ')[0].ToLowerInvariant() : null;
                    if (nick is not null && !NotifyTracker.IsValidNick(nick)) nick = null;
                    if (sub == "list" && nf.Length == 1)
                        Say(active, session.NotifyNicks.Count == 0 ? "no avisas de nadie" : $"aviso de: {string.Join(" · ", session.NotifyNicks)}");
                    else if (sub == "add" && nick is not null)
                        Say(active, session.AddNotify(nick) ? $"avisando de {nick}" : $"ya avisas de {nick}");
                    else if (sub == "del" && nick is not null)
                        Say(active, session.RemoveNotify(nick) ? $"ya no avisas de {nick}" : $"no avisabas de {nick}");
                    else Usage(active, info);
                }
                break;
            case "dcc":
                DccCommand(session, active, info, rest);
                break;
            case "script":
                ScriptCommand(active, info, rest);
                break;
            case "unignore":
                if (rest.Length == 0) Usage(active, info);
                else
                {
                    var mask = IgnoreMasks.Normalize(rest.Split(' ')[0]);
                    Say(active, session.RemoveIgnore(mask) ? $"ya no ignoras {mask}" : $"no ignorabas {mask}");
                }
                break;
        }
    }

    // /script load nombre | unload nombre | reload [nombre] | list; the host's answer is one line.
    private void ScriptCommand(Buffer active, CommandInfo info, string rest)
    {
        var a = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sub = a.Length > 0 ? a[0].ToLowerInvariant() : "";
        string? name = a.Length == 2 ? a[1] : null;
        if (a.Length > 2 || (sub is "load" or "unload" && name is null) || (sub == "list" && name is not null)
            || sub is not ("load" or "unload" or "reload" or "list"))
        {
            Usage(active, info);
            return;
        }
        if (_sessions.Scripts is not { } scripts)
        {
            Say(active, "los scripts no están disponibles");
            return;
        }
        Say(active, sub switch
        {
            "load" => scripts.Load(name!),
            "unload" => scripts.Unload(name!),
            "reload" => scripts.Reload(name),
            _ => scripts.List(),
        });
    }

    private static bool IsChannelName(string s) => s.Length > 0 && s[0] is '#' or '&' or '+' or '!';

    // /dcc send nick ruta (the path is the rest of the line, spaces included) | chat nick | list | close n | ip [dirección|-].
    private void DccCommand(NetworkSession session, Buffer active, CommandInfo info, string rest)
    {
        var a = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sub = a.Length > 0 ? a[0].ToLowerInvariant() : "";
        var arg = a.Length > 1 ? a[1] : "";
        switch (sub)
        {
            case "send":
                {
                    var p = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (p.Length == 2 && IsDccNick(p[0])) { session.DccSend(p[0], p[1]); return; }
                    break;
                }
            case "chat" when IsDccNick(arg) && !arg.Contains(' '):
                session.DccChat(arg);
                return;
            case "list" when arg.Length == 0:
                foreach (var line in session.DccListLines()) Say(active, line);
                return;
            case "close" when int.TryParse(arg, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int id) && id > 0:
                Say(active, session.DccClose(id) ? $"dcc: #{id} cerrado" : $"dcc: no hay #{id}");
                return;
            case "ip" when !arg.Contains(' '):
                if (arg == "-") _sessions.SetDccIp("");
                else if (arg.Length > 0)
                {
                    if (!DccAddress.TryParseConfigured(arg, out var ip)) { Say(active, "dcc: dirección no válida"); return; }
                    _sessions.SetDccIp(ip.ToString());
                }
                Say(active, _sessions.DccIp.Length == 0 ? "dcc: ip anunciada: automática" : $"dcc: ip anunciada: {_sessions.DccIp}");
                return;
        }
        Usage(active, info);
    }

    // One valid nick: not a channel, not several, not a "=nick" buffer name.
    private static bool IsDccNick(string s) => NotifyTracker.IsValidNick(s) && !IsChannelName(s) && s[0] != '=';

    private static void OneTarget(Buffer b, CommandInfo info) => Say(b, $"un solo destino por mensaje: {info.Usage}");

    private static void Usage(Buffer b, CommandInfo info) => Say(b, $"Uso: {info.Usage}");

    private void Help(Buffer b, string rest)
    {
        var name = rest.Split(' ')[0].TrimStart('/');
        var scripts = _sessions.Scripts;
        if (name.Length == 0)
        {
            Say(b, CommandCatalog.HelpList());
            if (scripts?.Commands is { Count: > 0 } verbs) Say(b, $"comandos de scripts: {string.Join(", ", verbs.Select(v => "/" + v))}");
        }
        else if (CommandCatalog.Find(name) is { } c) Say(b, $"{c.Usage} — {c.Help}");
        else if (scripts?.CommandOwner(name.ToLowerInvariant()) is { } file) Say(b, $"/{name.ToLowerInvariant()} — comando de {file}");
        else Say(b, $"Comando desconocido: /{name}. Usa /help.");
    }

    private static void Say(Buffer b, string text) =>
        b.Add(new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", text, IsSelf: false, IsHistory: false, IsMention: false));
}
