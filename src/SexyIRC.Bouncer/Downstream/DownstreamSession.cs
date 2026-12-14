using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using SexyIRC.Bouncer.History;
using SexyIRC.Bouncer.State;
using SexyIRC.Bouncer.Upstream;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer.Downstream;

/// <summary>
/// One downstream client connection: TLS server handshake, IRC registration (CAP, SASL PLAIN, PASS, NICK, USER),
/// authentication against <see cref="BouncerConfig"/>, and a synthesized registration burst that reflects the
/// live state of the chosen network's <see cref="UpstreamSession"/>. Clients that fail authentication get a
/// single <c>ERROR</c> line and are closed without touching the upstream.
/// <para>
/// Once registered the session replays the history the client missed, then relays live traffic. Delivery is
/// tracked per (network, client) in <see cref="BouncerState"/>: after each write of messages the session sends
/// <c>PING :sexyirc-ack-N</c>, and only the client's matching <c>PONG</c> advances the "last delivered" mark.
/// A successful socket write is not proof of delivery (a closed laptop leaves a half-open connection that keeps
/// accepting writes), so a client that drops before answering gets those lines again on its next attach:
/// repeats are tolerated, loss is not.
/// </para>
/// </summary>
public sealed class DownstreamSession : IAsyncDisposable
{
    /// <summary>Server name used before registration, and after it while the upstream has no server name.</summary>
    internal const string BouncerServerName = "sexyirc-bouncer";
    /// <summary>Longest accepted client line (IRCv3 tags + 512-byte message, with headroom); longer ones are skipped.</summary>
    internal const int MaxLineBytes = 16 * 1024;
    private const int NamesLineMaxBytes = 400;
    private const int SaslChunkLength = 400;
    private const int MaxSaslPayloadLength = 4096;
    /// <summary>Live lines queued for a client that is not reading before it is disconnected (it replays on return).</summary>
    private const int MaxQueuedLines = 10_000;
    /// <summary>Most queued lines written (and acknowledged) in one go.</summary>
    private const int MaxLinesPerWrite = 200;
    /// <summary>Unanswered delivery PINGs remembered; a later PONG confirms everything before it anyway.</summary>
    private const int MaxPendingAcks = 256;
    private const string AckTokenPrefix = "sexyirc-ack-";
    private static readonly TimeSpan StateSaveInterval = TimeSpan.FromSeconds(5);
    private static readonly string[] BaseCaps = ["server-time", "message-tags", "batch", "echo-message", "sasl"];
    /// <summary>Caps the bouncer asks of the network itself; offered to clients only when some upstream enabled them.</summary>
    internal static readonly string[] UpstreamCaps = ["multi-prefix", "away-notify", "extended-join", "account-notify"];
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    /// <summary>
    /// Password checks (PBKDF2, deliberately slow) running at once across all connections, so a flood of
    /// login attempts cannot occupy every CPU; the others wait (bounded by their registration deadline).
    /// </summary>
    private static readonly SemaphoreSlim PasswordChecks = new(2, 2);

    private readonly TcpClient _tcp;
    private readonly BouncerConfig _config;
    private readonly X509Certificate2 _certificate;
    private readonly HistoryStore _history;
    private readonly BouncerState _state;
    private readonly DownstreamListener _relay;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly TimeSpan _registrationTimeout;
    private readonly TimeProvider _time;
    private CancellationToken _registrationToken;
    private SslStream? _ssl;
    private int _disposed;

    // Registration state; only touched by the read loop.
    private string? _requestedNick;
    private string? _userName;
    private string? _password;
    private bool _capNegotiating;
    private bool _saslInProgress;
    private readonly StringBuilder _saslPayload = new();
    private UserIdentity? _saslIdentity;
    private string _serverName = BouncerServerName;
    private string _nick = "*";
    private volatile ImmutableHashSet<string> _caps = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private volatile bool _registered;

    // Delivery state (after registration).
    private string _relayUser = "";
    private volatile bool _attached;
    private readonly Channel<Delivery> _outbox = Channel.CreateBounded<Delivery>(
        new BoundedChannelOptions(MaxQueuedLines) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly object _ackLock = new();
    private readonly Queue<(string Token, DateTimeOffset Time)> _pendingAcks = new();
    private long _ackSeq;
    private int _batchSeq;
    private long _lastSaveTicks;
    private bool _stateDirty;

    /// <param name="config">The configuration at accept time; networks are looked up live in <paramref name="relay"/>.</param>
    internal DownstreamSession(TcpClient tcp, BouncerConfig config, X509Certificate2 certificate,
        HistoryStore history, BouncerState state, DownstreamListener relay, TimeSpan? registrationTimeout = null,
        TimeProvider? time = null)
    {
        _registrationTimeout = registrationTimeout ?? DownstreamListener.DefaultRegistrationTimeout;
        _time = time ?? TimeProvider.System;
        _tcp = tcp;
        _config = config;
        _certificate = certificate;
        _history = history;
        _state = state;
        _relay = relay;
    }

    /// <summary>The authenticated identity; meaningful once <see cref="IsRegistered"/>.</summary>
    public UserIdentity Identity { get; private set; }

    /// <summary>The network this client is attached to; null until registered.</summary>
    public UpstreamSession? Upstream { get; private set; }

    /// <summary>True once the client authenticated and received the synthesized registration burst.</summary>
    public bool IsRegistered => _registered;

    /// <summary>Capabilities this client negotiated with the bouncer.</summary>
    internal IReadOnlySet<string> EnabledCaps => _caps;

    /// <summary>True from just before the registration burst: live lines for <see cref="Upstream"/> are queued for it.</summary>
    internal bool IsAttached => _attached;

    /// <summary>Whether the client wants its own messages echoed back (it negotiated <c>echo-message</c>).</summary>
    internal bool WantsEcho => _caps.Contains("echo-message");

    /// <summary>
    /// One item of the live queue: a line to write, or (Message null) only a delivery time, used for the
    /// client's own messages that it does not get echoed but that still count as delivered.
    /// </summary>
    internal readonly record struct Delivery(IrcMessage? Message, DateTimeOffset? Time);
    /// <summary>
    /// Runs the TLS handshake and the client read loop until the client leaves or is rejected. The handshake and
    /// registration together must finish within the registration timeout, or the connection is closed (with an
    /// <c>ERROR</c> if TLS was established).
    /// </summary>
    internal async Task RunAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var token = linked.Token;
        // The deadline runs on the listener's clock (a manual one in tests).
        using var timer = new CancellationTokenSource(_registrationTimeout, _time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        _registrationToken = deadline.Token;

        SslStream ssl;
        try
        {
            ssl = new SslStream(_tcp.GetStream(), leaveInnerStreamOpen: false);
            _ssl = ssl;
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = false,
            }, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionFailure(e))
        {
            return; // not a TLS client, gone mid-handshake, or too slow
        }

        var reader = new LineReader(ssl, MaxLineBytes);
        try
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync(_registered ? token : deadline.Token).ConfigureAwait(false);
                if (line is null) return;
                if (!TryParse(line, out var message)) continue;
                if (!await HandleAsync(message).ConfigureAwait(false))
                {
                    await CloseGracefullyAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (!_registered && deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            await RejectSlowRegistrationAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionFailure(e)) { }
    }

    /// <summary>Best effort: tells a client that did not register in time why it is being closed.</summary>
    private async Task RejectSlowRegistrationAsync()
    {
        try
        {
            await WriteRawAsync("ERROR :Registration timed out").WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await CloseGracefullyAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionFailure(e) || e is TimeoutException) { }
    }

    // ---- outbound --------------------------------------------------------

    /// <summary>Writes one message to the client. All writes go through one serialized path and never interleave.</summary>
    internal Task WriteLineAsync(IrcMessage message) => WriteLinesAsync([IrcMessageFormatter.Format(message)]);

    /// <summary>Writes one raw line (without CR/LF) to the client, through the same serialized path.</summary>
    internal Task WriteRawAsync(string line) => WriteLinesAsync([line]);

    private async Task WriteLinesAsync(IReadOnlyList<string> lines)
    {
        var ssl = _ssl ?? throw new InvalidOperationException("TLS session not established.");
        var buffer = new StringBuilder();
        foreach (string line in lines)
            buffer.Append(line.Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n");
        byte[] bytes = Utf8.GetBytes(buffer.ToString());

        await _writeLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            await ssl.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
            await ssl.FlushAsync(_cts.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private string Reply(string numeric, params string[] parameters) =>
        IrcMessageFormatter.Format(new IrcMessage { Prefix = _serverName, Command = numeric, Parameters = [_nick, .. parameters] });

    // ---- inbound ---------------------------------------------------------

    private static bool TryParse(string line, out IrcMessage message)
    {
        try
        {
            message = IrcMessageParser.Parse(line);
            return message.Command.Length > 0;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException)
        {
            message = null!;
            return false;
        }
    }

    /// <summary>Handles one client line; returns false when the connection must be closed.</summary>
    private async Task<bool> HandleAsync(IrcMessage m)
    {
        switch (m.Command)
        {
            case "PING":
                await WriteRawAsync($":{_serverName} PONG {_serverName} :{m.GetParam(0)}").ConfigureAwait(false);
                return true;
            case "QUIT":
                return false;
        }

        if (_registered)
        {
            await HandleRegisteredAsync(m).ConfigureAwait(false);
            return true;
        }

        switch (m.Command)
        {
            case "CAP":
                await HandleCapAsync(m).ConfigureAwait(false);
                break;
            case "AUTHENTICATE":
                if (!await HandleAuthenticateAsync(m).ConfigureAwait(false)) return false;
                break;
            case "PASS":
                _password = m.GetParam(0);
                break;
            case "NICK":
                _requestedNick = m.GetParam(0);
                break;
            case "USER":
                _userName = m.GetParam(0);
                break;
            default:
                await WriteRawAsync(Reply("451", "You have not registered")).ConfigureAwait(false);
                break;
        }

        if (_requestedNick is not null && _userName is not null && !_capNegotiating)
            return await CompleteRegistrationAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>What the last <c>CAP LS</c> offered: <c>CAP REQ</c> is validated against it.</summary>
    private IReadOnlyCollection<string> _offeredCaps = BaseCaps;

    private async Task HandleCapAsync(IrcMessage m)
    {
        string sub = (m.GetParam(0) ?? "").ToUpperInvariant();
        switch (sub)
        {
            case "LS":
                _capNegotiating = true;
                bool v302 = int.TryParse(m.GetParam(1), NumberStyles.None, CultureInfo.InvariantCulture, out int version) && version >= 302;
                _offeredCaps = [.. BaseCaps, .. UpstreamCaps.Where(_relay.UpstreamCapsAvailable().Contains)];
                string offered = string.Join(' ', _offeredCaps.Select(c => v302 && c == "sasl" ? "sasl=PLAIN" : c));
                await WriteRawAsync(CapReply("LS", offered)).ConfigureAwait(false);
                break;
            case "LIST":
                await WriteRawAsync(CapReply("LIST", string.Join(' ', _caps))).ConfigureAwait(false);
                break;
            case "REQ":
                _capNegotiating = true;
                string requested = m.GetParam(1) ?? "";
                var changes = requested.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (changes.Length > 0 && changes.All(c => _offeredCaps.Contains(c.TrimStart('-'))))
                {
                    var caps = _caps;
                    foreach (string c in changes)
                        caps = c[0] == '-' ? caps.Remove(c[1..]) : caps.Add(c);
                    _caps = caps;
                    await WriteRawAsync(CapReply("ACK", requested)).ConfigureAwait(false);
                }
                else
                {
                    await WriteRawAsync(CapReply("NAK", requested)).ConfigureAwait(false);
                }
                break;
            case "END":
                _capNegotiating = false;
                break;
            default:
                await WriteRawAsync(Reply("410", sub, "Invalid CAP command")).ConfigureAwait(false);
                break;
        }
    }

    private string CapReply(string sub, string caps) => $":{_serverName} CAP {_nick} {sub} :{caps}";

    // ---- SASL PLAIN ------------------------------------------------------

    /// <summary>
    /// Handles one AUTHENTICATE step; returns false when the connection must be closed. A connection gets a
    /// single credential check, like the PASS path: a bad PLAIN payload ends it (904, then ERROR), so SASL
    /// cannot be used for repeated password guesses.
    /// </summary>
    private async Task<bool> HandleAuthenticateAsync(IrcMessage m)
    {
        string data = m.GetParam(0) ?? "";
        if (_saslIdentity is not null)
        {
            await WriteRawAsync(Reply("907", "You have already authenticated using SASL")).ConfigureAwait(false);
            return true;
        }

        if (!_saslInProgress)
        {
            if (string.Equals(data, "PLAIN", StringComparison.OrdinalIgnoreCase))
            {
                _saslInProgress = true;
                _saslPayload.Clear();
                await WriteRawAsync("AUTHENTICATE +").ConfigureAwait(false);
            }
            else
            {
                await WriteRawAsync(Reply("908", "PLAIN", "are available SASL mechanisms")).ConfigureAwait(false);
                await WriteRawAsync(Reply("904", "SASL authentication failed")).ConfigureAwait(false);
            }
            return true;
        }

        if (data == "*")
        {
            _saslInProgress = false;
            await WriteRawAsync(Reply("906", "SASL authentication aborted")).ConfigureAwait(false);
            return true;
        }
        if (data != "+") _saslPayload.Append(data);
        if (_saslPayload.Length > MaxSaslPayloadLength)
        {
            await FailSaslAsync("Invalid credentials").ConfigureAwait(false);
            return false;
        }
        if (data.Length == SaslChunkLength) return true; // more chunks follow

        _saslInProgress = false;
        var (identity, password) = DecodePlain(_saslPayload.ToString());
        string? error = await AuthenticateAsync(identity, password).ConfigureAwait(false);
        if (error is not null)
        {
            await FailSaslAsync(error).ConfigureAwait(false);
            return false;
        }

        var id = identity!.Value;
        _saslIdentity = id;
        string nick = _requestedNick ?? "*";
        await WriteLinesAsync(
        [
            Reply("900", $"{nick}!{id.User}@bouncer", id.User, $"You are now logged in as {id.User}"),
            Reply("903", "SASL authentication successful"),
        ]).ConfigureAwait(false);
        return true;
    }

    private Task FailSaslAsync(string error)
    {
        _saslInProgress = false;
        return WriteLinesAsync([Reply("904", "SASL authentication failed"), $"ERROR :{error}"]);
    }

    /// <summary>PLAIN payload: <c>authzid NUL authcid NUL password</c>; authzid must be empty or equal authcid.</summary>
    private static (UserIdentity? Identity, string? Password) DecodePlain(string base64)
    {
        string text;
        try
        {
            text = Utf8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return (null, null);
        }
        var parts = text.Split('\0');
        if (parts.Length != 3) return (null, null);
        if (parts[0].Length > 0 && parts[0] != parts[1]) return (null, null);
        return UserIdentity.TryParse(parts[1], out var id) ? (id, parts[2]) : (null, parts[2]);
    }

    // ---- authentication and registration ---------------------------------

    /// <summary>Null when the credentials are valid for an existing network, else the ERROR text to send.</summary>
    private async Task<string?> AuthenticateAsync(UserIdentity? identity, string? password)
    {
        // Verify the password first so an unauthenticated client cannot probe which networks exist.
        bool passwordOk = password is not null && await VerifyPasswordAsync(password).ConfigureAwait(false);
        if (!passwordOk || identity is not { } id || !string.Equals(id.User, _config.User, StringComparison.Ordinal))
            return "Invalid credentials";
        if (!_relay.HasNetwork(id.Network))
            return $"Unknown network {id.Network}";
        return null;
    }

    /// <summary>Runs the PBKDF2 check off the read loop, at most <c>PasswordChecks</c> at a time, within the registration deadline.</summary>
    private async Task<bool> VerifyPasswordAsync(string password)
    {
        await PasswordChecks.WaitAsync(_registrationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => PasswordHasher.Verify(password, _config.PasswordHash)).ConfigureAwait(false);
        }
        finally
        {
            PasswordChecks.Release();
        }
    }

    /// <summary>Identity from PASS: ZNC-style <c>user/net[@client]:password</c>, else USER's username with PASS as password.</summary>
    private (UserIdentity? Identity, string? Password) FromPass()
    {
        if (_password is { } pass)
        {
            int colon = pass.IndexOf(':');
            if (colon > 0 && UserIdentity.TryParse(pass[..colon], out var znc))
                return (znc, pass[(colon + 1)..]);
        }
        return UserIdentity.TryParse(_userName, out var id) ? (id, _password) : (null, _password);
    }

    private async Task<bool> CompleteRegistrationAsync()
    {
        UserIdentity identity;
        string? error;
        if (_saslIdentity is { } sasl)
        {
            identity = sasl;
            error = null;
        }
        else
        {
            var (id, password) = FromPass();
            error = await AuthenticateAsync(id, password).ConfigureAwait(false);
            identity = id ?? default;
        }

        if (error is not null)
        {
            await WriteRawAsync($"ERROR :{error}").ConfigureAwait(false);
            return false;
        }

        // Attach before snapshotting the upstream state for the burst, so no live line falls between the two;
        // what is queued meanwhile is written after the replay (lines also replayed are skipped there).
        var upstream = _relay.Attach(identity.Network, u =>
        {
            Identity = identity;
            Upstream = u;
            _attached = true;
        });
        if (upstream is null) // removed by a reload since the credentials were checked
        {
            await WriteRawAsync($"ERROR :Unknown network {identity.Network}").ConfigureAwait(false);
            return false;
        }
        await WriteLinesAsync(BuildRegistrationBurst(upstream)).ConfigureAwait(false);
        _registered = true;
        _ = Task.Run(() => DeliverAsync(upstream));
        return true;
    }

    /// <summary>
    /// 001–005, a short MOTD, and JOIN/332/353/366/324 per joined channel, 306 when away, all reflecting the upstream's current
    /// nick and state (or the configured nick while the upstream is disconnected).
    /// </summary>
    private List<string> BuildRegistrationBurst(UpstreamSession upstream)
    {
        var client = upstream.Client;
        var network = _config.Networks.FirstOrDefault(n => string.Equals(n.Name, upstream.NetworkName, StringComparison.Ordinal));
        string nick = FirstNonEmpty(client?.Nick, network?.Nick, _requestedNick)!;
        string user = FirstNonEmpty(network?.User, Identity.User)!;
        _relayUser = user;
        _serverName = FirstNonEmpty(client?.ServerName, BouncerServerName)!;
        _nick = nick;

        var lines = new List<string>
        {
            Reply("001", $"Welcome to the {upstream.NetworkName} network via {BouncerServerName}, {nick}"),
            Reply("002", $"Your host is {_serverName}, running {BouncerServerName}"),
            Reply("003", $"This connection is relayed by {BouncerServerName}"),
            Reply("004", _serverName, BouncerServerName, "iowx", "beIiklmnopstv"),
        };

        if (client is not null)
        {
            foreach (var isupport in Snapshot(() => client.IsupportLines))
            {
                var parameters = isupport.Parameters.Skip(1).ToArray();
                if (parameters.Length > 0) lines.Add(Reply("005", parameters));
            }
        }

        lines.Add(Reply("375", $"- {_serverName} Message of the day -"));
        lines.Add(Reply("376", "End of /MOTD command."));

        if (client is not null)
        {
            foreach (var channel in Snapshot(() => client.Channels))
            {
                lines.Add(IrcMessageFormatter.Format(new IrcMessage
                {
                    Prefix = $"{nick}!{user}@bouncer",
                    Command = "JOIN",
                    Parameters = [channel.Name],
                }));
                if (!string.IsNullOrEmpty(channel.Topic))
                    lines.Add(Reply("332", channel.Name, channel.Topic));
                bool multiPrefix = _caps.Contains("multi-prefix");
                lines.AddRange(NamesLines(channel.Name,
                    Snapshot(() => channel.Users).Select(u => multiPrefix ? u.DisplayAll : u.Display)));
                lines.Add(Reply("366", channel.Name, "End of /NAMES list."));
                if (channel.ModesKnown)
                    lines.Add(Reply("324", [channel.Name, .. Snapshot(() => channel.ModeParameters())]));
            }
            if (client.IsAway) lines.Add(Reply("306", "You have been marked as being away"));
        }
        return lines;
    }

    /// <summary>RPL_NAMREPLY lines of at most <see cref="NamesLineMaxBytes"/> bytes each.</summary>
    private IEnumerable<string> NamesLines(string channel, IEnumerable<string> names)
    {
        string head = $":{_serverName} 353 {_nick} = {channel} :";
        int headBytes = Utf8.GetByteCount(head);
        var current = new StringBuilder();
        int currentBytes = 0;
        foreach (string name in names)
        {
            int bytes = Utf8.GetByteCount(name) + (current.Length > 0 ? 1 : 0);
            if (current.Length > 0 && headBytes + currentBytes + bytes > NamesLineMaxBytes)
            {
                yield return head + current;
                current.Clear();
                currentBytes = 0;
                bytes = Utf8.GetByteCount(name);
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(name);
            currentBytes += bytes;
        }
        if (current.Length > 0) yield return head + current;
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>
    /// Copies upstream state owned by the connection's read thread. Those collections are not thread-safe, so a
    /// concurrent change can make enumeration throw; retry a few times before giving up.
    /// </summary>
    internal static T[] Snapshot<T>(Func<IEnumerable<T>> source)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return source().ToArray();
            }
            catch (InvalidOperationException) when (attempt < 10)
            {
                Thread.Yield();
            }
        }
    }

    // ---- registered traffic ----------------------------------------------

    /// <summary>Client lines after registration: answered locally, relayed as own messages, or forwarded upstream.</summary>
    private async Task HandleRegisteredAsync(IrcMessage m)
    {
        var upstream = Upstream!;
        switch (m.Command)
        {
            case "CAP":
                if (string.Equals(m.GetParam(0), "LIST", StringComparison.OrdinalIgnoreCase))
                    await WriteRawAsync(CapReply("LIST", string.Join(' ', _caps))).ConfigureAwait(false);
                return; // capability changes after registration are not supported
            case "PASS":
            case "USER":
            case "AUTHENTICATE":
                return;
            case "PONG":
                // Clients differ on where the PING token goes ("PONG :t", "PONG t server", "PONG server :t").
                Acknowledge(m.Parameters.FirstOrDefault(p => p.StartsWith(AckTokenPrefix, StringComparison.Ordinal)));
                return; // the bouncer answers upstream PINGs itself
            case "PRIVMSG":
            case "NOTICE":
                await SendOwnMessageAsync(upstream, m).ConfigureAwait(false);
                return;
            case "MODE" when m.Parameters.Count == 1 && ChannelModesReply(upstream, m.Parameters[0]) is { } reply:
                // A bare MODE for a channel whose modes the upstream already knows: answered from them, only to this client.
                await WriteRawAsync(reply).ConfigureAwait(false);
                return;
            default:
                upstream.SendFromClient(ForUpstream(m));
                return;
        }
    }

    /// <summary>The 324 for <paramref name="channel"/> as in the attach burst, or null when its modes are not known yet.</summary>
    private string? ChannelModesReply(UpstreamSession upstream, string channel)
    {
        if (upstream.Client?.GetChannel(channel) is not { ModesKnown: true } known) return null;
        return Reply("324", [known.Name, .. Snapshot(() => known.ModeParameters())]);
    }

    /// <summary>
    /// Sends the client's PRIVMSG/NOTICE upstream and makes sure the other clients (and history) see it: with
    /// upstream <c>echo-message</c> the real echo is relayed when it arrives; without it the bouncer fabricates one.
    /// Messages to services, alone or among several targets (<see cref="IrcTargets.AnyServices"/>), are sent but never stored or shared,
    /// as they may carry passwords, and neither are CTCP requests and replies other than ACTION
    /// (<see cref="UpstreamSession.IsPrivateCtcp"/>). While the upstream is down the message is not sent and only this client is told.
    /// </summary>
    private async Task SendOwnMessageAsync(UpstreamSession upstream, IrcMessage m)
    {
        string? targets = m.GetParam(0);
        string? text = m.GetParam(1);
        var client = upstream.Client;
        if (client is null || !upstream.IsRegistered)
        {
            await WriteRawAsync($":{_serverName} NOTICE {_nick} :[bouncer] {upstream.NetworkName} desconectada; mensaje no enviado")
                .ConfigureAwait(false);
            return;
        }
        if (string.IsNullOrEmpty(targets) || text is null)
        {
            upstream.SendFromClient(ForUpstream(m)); // malformed: let the server answer it
            return;
        }

        if (UpstreamSession.IsPrivateCtcp(text))
        {
            // Automatic CTCP replies and /ctcp: just sent, no fabricated echo, no history, no other clients.
            upstream.SendFromClient(ForUpstream(m));
            return;
        }

        if (IrcTargets.AnyServices(targets))
        {
            // Passwords may travel in it: sent as is, no echo expected or fabricated, nothing stored for any target.
            upstream.ExpectPrivateEcho(m.Command, targets, text);
            upstream.SendFromClient(ForUpstream(m));
            return;
        }

        bool upstreamEchoes = Snapshot(() => client.EnabledCaps).Contains("echo-message");
        string[] each = IrcTargets.Split(targets);
        if (upstreamEchoes)
        {
            // Registered before sending, so the echo cannot arrive before it is expected.
            foreach (string target in each) _relay.ExpectEcho(this, m.Command, target, text);
            upstream.SendFromClient(ForUpstream(m));
            return;
        }

        upstream.SendFromClient(ForUpstream(m));
        string time = DateTimeOffset.UtcNow.UtcDateTime.ToString(HistoryStore.TimeFormat, CultureInfo.InvariantCulture);
        foreach (string target in each)
        {
            var echo = new IrcMessage
            {
                Tags = new Dictionary<string, string?> { ["time"] = time },
                Prefix = $"{client.Nick}!{_relayUser}@bouncer",
                Command = m.Command,
                Parameters = [target, text],
            };
            _relay.RelayOwnMessage(this, upstream, target, echo);
        }
    }

    /// <summary>
    /// The client's line as sent upstream: without the client's prefix or tags (the upstream may not have
    /// negotiated message-tags), re-serialised (so a one-word trailing parameter loses its optional colon).
    /// </summary>
    private static string ForUpstream(IrcMessage m) =>
        IrcMessageFormatter.Format(new IrcMessage { Command = m.Command, Parameters = m.Parameters });

    /// <summary>Queues a live line (or a delivered-only marker); a client too far behind is disconnected.</summary>
    internal void Enqueue(Delivery delivery)
    {
        if (!_attached || _outbox.Writer.TryWrite(delivery) || Volatile.Read(ref _disposed) != 0) return;
        Console.Error.WriteLine($"sexyirc-bouncer: [{Identity.Network}] client {Identity.Client} is not reading, disconnecting");
        _ = Task.Run(() => DisposeAsync().AsTask());
    }

    /// <summary>
    /// Text of the NOTICE a client gets when it attaches while the network is down, with the last upstream error
    /// when there is one (flattened to one line).
    /// </summary>
    internal static string UpstreamDownNotice(string network, string? lastError)
    {
        string notice = $"[bouncer] {network} desconectada, reconectando…";
        if (string.IsNullOrWhiteSpace(lastError)) return notice;
        string reason = string.Join(' ', lastError.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{notice} (último error: {reason})";
    }

    /// <summary>Replays missed history, then writes queued live lines until the session ends.</summary>
    private async Task DeliverAsync(UpstreamSession upstream)
    {
        try
        {
            if (!upstream.IsRegistered)
                await WriteRawAsync($":{_serverName} NOTICE {_nick} :{UpstreamDownNotice(upstream.NetworkName, upstream.LastError)}")
                    .ConfigureAwait(false);

            // A count per line: identical lines in the same millisecond are distinct messages, so each
            // replayed copy may skip only one queued copy.
            var replayed = new Dictionary<string, int>(StringComparer.Ordinal);
            DateTimeOffset? latest = await ReplayAsync(replayed).ConfigureAwait(false);

            // The first round flushes what was queued during the replay together with the replay's
            // acknowledgement, so one PONG never confirms a replayed time while older queued lines are unwritten.
            var reader = _outbox.Reader;
            var lines = new List<string>();
            do
            {
                while (true)
                {
                    lines.Clear();
                    while (lines.Count < MaxLinesPerWrite && reader.TryRead(out var d))
                    {
                        latest = Later(latest, d.Time);
                        if (d.Message is not { } m) continue;
                        if (replayed.Count > 0 && TakeReplayed(replayed, ReplayKey(m))) continue;
                        if (ForClient(m, replay: false, batchId: null) is { } line) lines.Add(line);
                    }
                    if (latest is { } t) lines.Add(AckPing(t));
                    latest = null;
                    if (lines.Count == 0) break;
                    await WriteLinesAsync(lines).ConfigureAwait(false);
                }
            }
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false));
        }
        catch (Exception e) when (IsConnectionFailure(e)) { }
        catch (Exception e)
        {
            Console.Error.WriteLine($"sexyirc-bouncer: [{Identity.Network}] delivery to {Identity.Client} failed: {e.Message}");
            await _cts.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes, per target, the PRIVMSG/NOTICE lines after this client's last delivered mark (or the last
    /// <see cref="BouncerConfig.NewClientBacklog"/> for a client never seen). Records each replayed line in
    /// <paramref name="replayed"/> and returns the latest replayed time. The mark itself is not moved here.
    /// </summary>
    private async Task<DateTimeOffset?> ReplayAsync(Dictionary<string, int> replayed)
    {
        string network = Identity.Network;
        var since = _state.GetLastDelivered(network, Identity.Client);
        bool batch = _caps.Contains("batch");
        DateTimeOffset? latest = null;

        foreach (string target in _history.Targets(network))
        {
            var messages = since is { } s
                ? _history.ReadSince(network, target, s).Where(IsReplayable).ToList()
                : ReadBacklog(network, target);
            if (messages.Count == 0) continue;

            string? batchId = batch ? $"replay{Interlocked.Increment(ref _batchSeq)}" : null;
            var lines = new List<string>(messages.Count + 2);
            if (batchId is not null) lines.Add($":{_serverName} BATCH +{batchId} chathistory {target}");
            foreach (var m in messages)
            {
                string key = ReplayKey(m);
                replayed[key] = replayed.GetValueOrDefault(key) + 1;
                latest = Later(latest, TimeOf(m));
                lines.Add(ForClient(m, replay: true, batchId)!);
            }
            if (batchId is not null) lines.Add($":{_serverName} BATCH -{batchId}");
            await WriteLinesAsync(lines).ConfigureAwait(false);
        }
        return latest;
    }

    /// <summary>The last <see cref="BouncerConfig.NewClientBacklog"/> replayable lines (JOIN/PART etc. do not count).</summary>
    private List<IrcMessage> ReadBacklog(string network, string target)
    {
        int count = _config.NewClientBacklog;
        if (count <= 0) return [];
        for (int want = count; ; want *= 2)
        {
            var all = _history.ReadLast(network, target, want);
            var messages = all.Where(IsReplayable).ToList();
            if (messages.Count >= count || all.Count < want || want >= count * 64)
                return messages.Count > count ? messages.GetRange(messages.Count - count, count) : messages;
        }
    }

    private static bool IsReplayable(IrcMessage m) => m.Command is "PRIVMSG" or "NOTICE";

    /// <summary>
    /// <paramref name="m"/> as this client may see it: <c>time</c> only with server-time, <c>batch</c> only with
    /// batch, other tags only with message-tags. Replayed text gets a <c>[HH:mm] </c> prefix (bouncer local time)
    /// when the client lacks server-time. Null when the client cannot receive the line at all.
    /// </summary>
    private string? ForClient(IrcMessage m, bool replay, string? batchId)
    {
        var caps = _caps;
        if (Downgrade(m, caps, Upstream?.Client?.Isupport.PrefixChars ?? "~&@%+") is not { } downgraded) return null;
        m = downgraded;
        bool serverTime = caps.Contains("server-time");
        bool batch = caps.Contains("batch");
        bool messageTags = caps.Contains("message-tags");
        if ((m.Command == "BATCH" && !batch) || (m.Command == "TAGMSG" && !messageTags)) return null;

        var tags = new Dictionary<string, string?>();
        if (batchId is not null) tags["batch"] = batchId;
        foreach (var (key, value) in m.Tags)
        {
            bool keep = key switch
            {
                "time" => serverTime,
                "batch" => batch && batchId is null,
                _ => messageTags,
            };
            if (keep) tags[key] = value;
        }

        var parameters = m.Parameters;
        if (replay && !serverTime && IsReplayable(m) && parameters.Count >= 2 && TimeOf(m) is { } time)
            parameters = [.. parameters.Take(parameters.Count - 1), WithTimePrefix(parameters[^1], time)];

        return IrcMessageFormatter.Format(new IrcMessage { Tags = tags, Prefix = m.Prefix, Command = m.Command, Parameters = parameters });
    }

    /// <summary>
    /// <paramref name="m"/> stripped back to the caps the client negotiated: AWAY without <c>away-notify</c> and
    /// ACCOUNT without <c>account-notify</c> are dropped (null), JOIN loses its account and real name without
    /// <c>extended-join</c>, and NAMES keep only each nick's highest prefix without <c>multi-prefix</c>.
    /// </summary>
    internal static IrcMessage? Downgrade(IrcMessage m, IReadOnlySet<string> clientCaps, string prefixChars)
    {
        switch (m.Command)
        {
            case "AWAY":
                return clientCaps.Contains("away-notify") ? m : null;
            case "ACCOUNT":
                return clientCaps.Contains("account-notify") ? m : null;
            case "JOIN" when m.Parameters.Count > 1 && !clientCaps.Contains("extended-join"):
                return Copy(m, [m.Parameters[0]]);
            case "353" when m.Parameters.Count > 0 && !clientCaps.Contains("multi-prefix"):
                var names = m.Parameters[^1].Split(' ').Select(n =>
                {
                    int i = 0;
                    while (i < n.Length && prefixChars.Contains(n[i])) i++;
                    return i > 1 ? n[0] + n[i..] : n;
                });
                return Copy(m, [.. m.Parameters.Take(m.Parameters.Count - 1), string.Join(' ', names)]);
            default:
                return m;
        }
    }

    private static IrcMessage Copy(IrcMessage m, IReadOnlyList<string> parameters) =>
        new() { Tags = m.Tags, Prefix = m.Prefix, Command = m.Command, Parameters = parameters };

    /// <summary><c>[HH:mm] text</c>; for CTCP ACTION the prefix goes inside the action text; other CTCP untouched.</summary>
    private static string WithTimePrefix(string text, DateTimeOffset time)
    {
        const string action = "\u0001ACTION ";
        string stamp = "[" + time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) + "] ";
        if (text.StartsWith(action, StringComparison.Ordinal)) return action + stamp + text[action.Length..];
        if (text.StartsWith('\u0001')) return text;
        return stamp + text;
    }

    internal static DateTimeOffset? TimeOf(IrcMessage m) =>
        m.Tags.TryGetValue("time", out string? value)
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : null;

    /// <summary>Identity of a line as stored (time normalised like the history store) for replay/live dedupe.</summary>
    private static string ReplayKey(IrcMessage m)
    {
        string time = TimeOf(m) is { } t ? t.UtcDateTime.ToString(HistoryStore.TimeFormat, CultureInfo.InvariantCulture) : "";
        return string.Join('\0', [time, m.Prefix ?? "", m.Command, .. m.Parameters]);
    }

    private static bool TakeReplayed(Dictionary<string, int> replayed, string key)
    {
        if (!replayed.TryGetValue(key, out int n)) return false;
        if (n <= 1) replayed.Remove(key);
        else replayed[key] = n - 1;
        return true;
    }

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    // ---- delivery acknowledgement ----------------------------------------

    /// <summary>A PING whose PONG confirms that the client read every line written before it (up to <paramref name="time"/>).</summary>
    private string AckPing(DateTimeOffset time)
    {
        string token = AckTokenPrefix + Interlocked.Increment(ref _ackSeq).ToString(CultureInfo.InvariantCulture);
        lock (_ackLock)
        {
            if (_pendingAcks.Count >= MaxPendingAcks) _pendingAcks.Dequeue();
            _pendingAcks.Enqueue((token, time));
        }
        return $"PING :{token}";
    }

    private void Acknowledge(string? token)
    {
        if (token is null || !token.StartsWith(AckTokenPrefix, StringComparison.Ordinal)) return;
        DateTimeOffset? time = null;
        bool save;
        lock (_ackLock)
        {
            if (!_pendingAcks.Any(a => a.Token == token)) return;
            while (_pendingAcks.TryDequeue(out var a))
            {
                time = a.Time;
                if (a.Token == token) break;
            }
            _state.SetLastDelivered(Identity.Network, Identity.Client, time!.Value);
            _stateDirty = true;
            long now = Environment.TickCount64;
            save = now - _lastSaveTicks >= StateSaveInterval.TotalMilliseconds;
            if (save) _lastSaveTicks = now;
        }
        if (save) SaveState();
    }

    private void SaveState()
    {
        lock (_ackLock) _stateDirty = false;
        try
        {
            _state.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"sexyirc-bouncer: cannot save state: {e.Message}");
        }
    }

    // ---- lifecycle -------------------------------------------------------

    private static bool IsConnectionFailure(Exception e) =>
        e is IOException or SocketException or AuthenticationException or Win32Exception
            or ObjectDisposedException or OperationCanceledException;

    /// <summary>Ends TLS cleanly so the client reads everything already sent (e.g. ERROR) before EOF.</summary>
    private async Task CloseGracefullyAsync()
    {
        if (_ssl is not { } ssl) return;
        try
        {
            await _writeLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                await ssl.ShutdownAsync().ConfigureAwait(false);
                _tcp.Client.Shutdown(SocketShutdown.Send);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception e) when (IsConnectionFailure(e)) { }
    }

    /// <summary>
    /// Stops relaying to this client, sends it <c>ERROR :<paramref name="error"/></c> and closes the connection
    /// (best effort, within <paramref name="timeout"/> per step); the read loop then ends and the listener
    /// disposes the session. Used when its network is removed or restarted by a reload.
    /// </summary>
    internal async Task CloseWithErrorAsync(string error, TimeSpan timeout)
    {
        _attached = false;
        try
        {
            if (_ssl is not null)
            {
                await WriteRawAsync($"ERROR :{error}").WaitAsync(timeout).ConfigureAwait(false);
                await CloseGracefullyAsync().WaitAsync(timeout).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (IsConnectionFailure(e) || e is TimeoutException) { }
        finally
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        _attached = false;
        _outbox.Writer.TryComplete();
        bool dirty;
        lock (_ackLock) dirty = _stateDirty;
        if (dirty) SaveState();
        _cts.Cancel();
        _ssl?.Dispose();
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>Reads LF-terminated lines (CR optional) as UTF-8, skipping lines longer than the limit.</summary>
    private sealed class LineReader(Stream stream, int maxLineBytes)
    {
        private readonly byte[] _buffer = new byte[maxLineBytes];
        private int _start;
        private int _end;
        private bool _discarding; // inside an overlong line: drop bytes up to the next LF

        /// <summary>The next line, or null at end of stream.</summary>
        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                int lf = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                if (lf >= 0)
                {
                    int start = _start;
                    int length = lf - start;
                    _start = lf + 1;
                    if (_discarding)
                    {
                        _discarding = false;
                        continue;
                    }
                    if (length > 0 && _buffer[start + length - 1] == (byte)'\r') length--;
                    return Utf8.GetString(_buffer, start, length);
                }

                if (_start > 0)
                {
                    Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }
                if (_end == _buffer.Length)
                {
                    _discarding = true;
                    _end = 0;
                }

                int read = await stream.ReadAsync(_buffer.AsMemory(_end), ct).ConfigureAwait(false);
                if (read == 0) return null;
                _end += read;
            }
        }
    }
}
