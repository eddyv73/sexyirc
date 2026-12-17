using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// Protocol events beyond chat and membership: modes and server capabilities.
public sealed partial class NetworkSession
{
    private readonly WhoisCollector _whois = new();
    private CaseMapping _caseMapping = CaseMapping.Rfc1459;

    /// <summary>The network's CHANTYPES (ISUPPORT) as seen by the UI: what a channel name starts with ("#&amp;" until announced).</summary>
    public string ChannelTypes { get; private set; } = "#&";

    /// <summary>The network's CASEMAPPING (ISUPPORT) as seen by the UI; copied to every buffer.</summary>
    public CaseMapping CaseMapping { get => _caseMapping; private set => Set(ref _caseMapping, value); }

    // Copy of Entry.Ignores for the IRC thread, replaced whole on the UI thread.
    private volatile string[] _ignoreSnapshot = [];

    public IReadOnlyList<string> Ignores => Entry.Ignores;

    /// <summary>Ignores <paramref name="mask"/> (already normalized); false if it was already there. Saves.</summary>
    public bool AddIgnore(string mask)
    {
        if (Entry.Ignores.Contains(mask, StringComparer.OrdinalIgnoreCase)) return false;
        Entry.Ignores.Add(mask);
        _ignoreSnapshot = [.. Entry.Ignores];
        _save(_config);
        return true;
    }

    /// <summary>Stops ignoring <paramref name="mask"/>; false if it was not there. Saves.</summary>
    public bool RemoveIgnore(string mask)
    {
        int i = Entry.Ignores.FindIndex(m => string.Equals(m, mask, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        Entry.Ignores.RemoveAt(i);
        _ignoreSnapshot = [.. Entry.Ignores];
        _save(_config);
        return true;
    }

    // IRC thread: folds with the client's own casemapping, not the UI copy.
    private bool IsIgnored(IrcClient c, string? mask) => IgnoreMasks.Matches(_ignoreSnapshot, mask, c.CaseMapping);

    private void WireProtocol(IrcClient c)
    {
        c.IsupportChanged += (_, _) =>
        {
            var mapping = c.CaseMapping;
            string chanTypes = c.Isupport.ChanTypes;
            PostFor(c, () =>
            {
                ApplyCaseMapping(mapping);
                ChannelTypes = chanTypes;
            });
        };

        c.ModeChanged += (_, e) =>
        {
            if (!e.IsChannel)
            {
                string who = e.Setter ?? c.Nick;
                PostFor(c, () => AddLine(ServerBuffer, LineKind.Mode, "", ModeText.User(who, e.Changes)));
                return;
            }
            // Read here, on the IRC thread: the client's channel after this change.
            var channel = c.GetChannel(e.Target);
            string? modes = channel is { ModesKnown: true } ? channel.DisplayModes : null;
            var users = SnapshotUsers(c, e.Target);
            string setter = e.Setter ?? c.ServerName ?? Entry.Name;
            PostFor(c, () =>
            {
                if (!e.IsReply) ApplyBanModes(e.Target, setter, e.Changes);
                if (Find(e.Target) is not { Kind: BufferKind.Channel, IsJoined: true } b)
                {
                    // A reply for a channel we are not in (e.g. /mode #otro, or one we were kicked from): tell the
                    // user where they look.
                    if (e.IsReply)
                    {
                        string current = ModeText.Current(e.Changes);
                        AddLine(ActiveOrServer(), LineKind.System, "", $"modos de {e.Target}: {(current.Length == 0 ? "(ninguno)" : current)}");
                    }
                    return;
                }
                b.Modes = modes;
                SetUsers(b, users);
                if (e.IsReply) return;
                foreach (var line in ModeText.Channel(setter, e.Changes)) AddLine(b, LineKind.Mode, "", line);
            });
        };
    }

    private void WireKickInvite(IrcClient c)
    {
        // Our own 305/306 are consumed by the client and reach the UI only through AwayChanged (never as NumericReply).
        c.AwayChanged += (_, e) =>
        {
            if (e.IsSelf)
            {
                bool away = e.IsAway;
                PostFor(c, () =>
                {
                    IsAway = away;
                    AddLine(ActiveOrServer(), LineKind.System, "", away ? "estás ausente" : "ya no estás ausente");
                });
                return;
            }
            // away-notify: refresh the member lists the nick is in (the client already flagged the user).
            var channels = c.Channels.Where(ch => ch.TryGet(e.Nick, out IrcUser _)).Select(ch => ch.Name).ToList();
            var users = channels.ToDictionary(ch => ch, ch => SnapshotUsers(c, ch), StringComparer.OrdinalIgnoreCase);
            PostFor(c, () =>
            {
                foreach (var (name, list) in users)
                    if (Find(name) is { Kind: BufferKind.Channel } b) SetUsers(b, list);
            });
        };

        c.NumericReply += (_, e) =>
        {
            var m = e.Message;
            if (HandleListNumeric(c, e.Code, m)) return;
            PostFor(c, () =>
            {
                if (e.Code == 302 && CompleteUserhost(m)) return;
                if (HandleBanNumeric(e.Code, m)) return;
                EndBanListOnError(e.Code, m);
                // 303 is always swallowed (a reply to another client of a shared connection must not show); the MONITOR
                // numerics only belong to the tracker in Monitor mode, else they show as any numeric.
                if (e.Code == 303)
                {
                    AddNotifyChanges(_notify.OnIson(m.GetParam(m.Parameters.Count - 1) ?? ""));
                    return;
                }
                if (e.Code is >= 730 and <= 734 && _notify.Mode == NotifyMode.Monitor)
                {
                    if (e.Code is 730 or 731) AddNotifyChanges(_notify.OnMonitor(e.Code == 730, m.GetParam(m.Parameters.Count - 1) ?? ""));
                    else if (e.Code == 734) SendNotify(_notify.OnMonitorFull(Entry.Notify));
                    return;
                }
                if (JoinRefusals.Contains(e.Code) && m.GetParam(1) is { } refused) JoinRefused?.Invoke(this, refused);
                if (WhoisCollector.IsWhois(e.Code))
                {
                    if (_whois.Add(m) is not { } block) return;
                    var target = Find(block.Nick) is { Kind: BufferKind.Query } q ? q : ActiveOrServer();
                    foreach (var line in block.Lines) AddLine(target, LineKind.System, "", line);
                }
                else if (NumericText.IsError(e.Code))
                    AddIfText(ActiveOrServer(), NumericText.Error(m));
                else
                    AddIfText(ServerBuffer, NumericText.Generic(m));
            });
        };

        c.NamesReceived += (_, e) =>
        {
            var names = e.Names.ToList();
            PostFor(c, () =>
            {
                if (!_namesRequested.Remove(e.Channel)) return;   // the NAMES that comes with a JOIN is not shown
                AddLine(ActiveOrServer(), LineKind.System, "", $"nicks en {e.Channel} ({names.Count}): {string.Join(' ', names)}");
            });
        };

        c.Kicked += (_, e) =>
        {
            bool self = SameNick(e.Nick, c.Nick);
            var users = SnapshotUsers(c, e.Channel);
            PostFor(c, () =>
            {
                if (self) ForgetChannel(e.Channel);    // never rejoined by itself after a kick
                if (Find(e.Channel) is not { Kind: BufferKind.Channel } b) return;
                AddLine(b, LineKind.Kick, e.Kicker, $"{e.Kicker} echó a {e.Nick}{Reason(e.Reason)}", self);
                if (self)
                {
                    // Stay in the list, marked as out; no automatic rejoin.
                    b.IsJoined = false;
                    b.Modes = null;
                }
                SetUsers(b, self ? [] : users);
                ToScripts("kick", ("channel", e.Channel), ("nick", e.Kicker), ("kicked", e.Nick), ("reason", e.Reason));
            });
        };

        c.Invited += (_, e) =>
        {
            if (IsIgnored(c, e.InviterMask)) return;
            PostFor(c, () =>
                AddLine(ActiveOrServer(), LineKind.System, "", $"{e.Inviter} te invita a {e.Channel} — /join {e.Channel}"));
        };
    }

    // Own CTCP (echo-message) and replayed history are never answered nor shown. A DCC request is an offer for us
    // only when sent to our nick; it never goes through the automatic replies.
    private void WireCtcp(IrcClient c)
    {
        c.CtcpReceived += (_, e) =>
        {
            if (e.IsSelf || e.IsHistory || IsIgnored(c, e.SenderMask)) return;
            if (e.Command == "DCC" && !e.IsReply)
            {
                if (!SameNick(e.Target, c.Nick)) return;
                string sender = e.Sender, args = e.Args;
                PostFor(c, () => OnDccRequest(sender, args));
                return;
            }
            PostFor(c, () =>
            {
                if (e.IsReply)
                {
                    AddLine(ActiveOrServer(), LineKind.System, "", CtcpResponder.ReplyLine(e.Sender, e.Command, e.Args));
                    return;
                }
                // Over the rate limit neither answered nor shown: a flood must not fill the server buffer.
                var reply = _ctcp.Reply(e.Command, e.Args, out bool limited);
                if (limited) return;
                AddLine(ServerBuffer, LineKind.System, "", CtcpResponder.RequestLine(e.Sender, e.Command));
                if (reply is { } r) c.SendCtcpReply(e.Sender, r.Command, r.Args);
            });
        };
    }

    // ---- operator actions -------------------------------------------------

    /// <summary>A /ban waiting for the USERHOST answer that tells the host of <see cref="Nick"/>.</summary>
    private sealed record PendingBan(Buffer Channel, string Nick, string? KickReason, DateTimeOffset Queued);

    private static readonly TimeSpan PendingBanLifetime = TimeSpan.FromSeconds(15);

    // An expired request is never executed: its reply may never come, or belong to a later one.
    private void DropExpiredBans() =>
        _pendingBans.RemoveAll(p => _time.GetUtcNow() - p.Queued > PendingBanLifetime);

    private readonly List<PendingBan> _pendingBans = [];

    internal static string BanMask(string host) => $"*!*@{host}";

    /// <summary>"MODE #c +oo a b": one line per <c>MODES=</c> targets.</summary>
    public void SetMemberModes(Buffer channel, char mode, bool adding, IReadOnlyList<string> nicks)
    {
        if (!TryClient(out var client)) return;
        int max = Math.Max(1, client.Isupport.MaxModes);
        string sign = adding ? "+" : "-";
        for (int i = 0; i < nicks.Count; i += max)
        {
            var chunk = nicks.Skip(i).Take(max).ToList();
            client.Send($"MODE {channel.Name} {sign}{new string(mode, chunk.Count)} {string.Join(' ', chunk)}");
        }
    }

    /// <summary>
    /// Bans a nick (by the host we know, or asking USERHOST first) or a mask as it is. <paramref name="kickReason"/>:
    /// null = only ban, "" = kick without reason after the ban, text = kick with that reason.
    /// </summary>
    public void Ban(Buffer channel, string nickOrMask, string? kickReason)
    {
        if (!TryClient(out var client)) return;
        if (nickOrMask.Contains('!') || nickOrMask.Contains('@'))
        {
            client.Send($"MODE {channel.Name} +b {nickOrMask}");   // a mask names no one to kick
            return;
        }
        if (client.HostOf(nickOrMask) is { } host)
        {
            SendBan(client, channel, nickOrMask, BanMask(host), kickReason);
            return;
        }
        DropExpiredBans();
        _pendingBans.Add(new PendingBan(channel, nickOrMask, kickReason, _time.GetUtcNow()));
        client.Send($"USERHOST {nickOrMask}");
    }

    public void Unban(Buffer channel, string nickOrMask)
    {
        if (!TryClient(out var client)) return;
        client.Send($"MODE {channel.Name} -b {nickOrMask}");
    }

    private static void SendBan(IrcClient client, Buffer channel, string nick, string mask, string? kickReason)
    {
        client.Send($"MODE {channel.Name} +b {mask}");
        if (kickReason is not null)
            client.Send(kickReason.Length == 0 ? $"KICK {channel.Name} {nick}" : $"KICK {channel.Name} {nick} :{kickReason}");
    }

    /// <summary>Handles a 302 for a pending /ban; false when it is not one (it is then shown as any numeric).</summary>
    private bool CompleteUserhost(IrcMessage m)
    {
        DropExpiredBans();
        if (_pendingBans.Count == 0) return false;
        string reply = m.GetParam(1) ?? "";
        if (reply.Trim().Length == 0)
        {
            // Empty: the nick is not online; USERHOST answers in order, so it is the oldest request.
            var gone = _pendingBans[0];
            _pendingBans.RemoveAt(0);
            AddLine(gone.Channel, LineKind.System, "", $"{gone.Nick}: no existe ese nick");
            return true;
        }
        bool any = false;
        foreach (var entry in reply.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = entry.IndexOf('=');
            int at = entry.LastIndexOf('@');
            if (eq <= 0 || at < eq) continue;
            string nick = entry[..eq].TrimEnd('*');
            int i = _pendingBans.FindIndex(p => SameNick(p.Nick, nick));
            if (i < 0) continue;
            var pending = _pendingBans[i];
            _pendingBans.RemoveAt(i);
            any = true;
            if (_client is { } client && State == SessionState.Connected)
                SendBan(client, pending.Channel, pending.Nick, BanMask(entry[(at + 1)..]), pending.KickReason);
        }
        return any;
    }

    private void AddIfText(Buffer b, string text)
    {
        if (text.Length > 0) AddLine(b, LineKind.System, "", text);
    }

    private void ApplyCaseMapping(CaseMapping mapping)
    {
        CaseMapping = mapping;
        ServerBuffer.CaseMapping = mapping;
        foreach (var b in Buffers) b.CaseMapping = mapping;
    }
}
