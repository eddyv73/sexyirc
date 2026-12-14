namespace SexyIRC.Core.Irc;

/// <summary>Origin/target of a chat line: a channel, a private query, or the server tab.</summary>
public enum MessageScope
{
    Server,
    Channel,
    Private,
}

public sealed class RawMessageEventArgs(IrcMessage message) : EventArgs
{
    public IrcMessage Message { get; } = message;
}

public sealed class ChatMessageEventArgs(
    MessageScope scope, string? target, string sender, string text, bool isAction, bool isNotice,
    DateTimeOffset? time = null, string? msgId = null, bool isHistory = false, bool isSelf = false,
    string? sourceMask = null) : EventArgs
{
    public MessageScope Scope { get; } = scope;
    /// <summary>Channel name or query nick. Null for pure server messages.</summary>
    public string? Target { get; } = target;
    public string Sender { get; } = sender;
    public string Text { get; } = text;
    public bool IsAction { get; } = isAction;
    public bool IsNotice { get; } = isNotice;
    /// <summary>Server-provided time (IRCv3 <c>time</c> tag) or the local receive time.</summary>
    public DateTimeOffset Time { get; } = time ?? DateTimeOffset.UtcNow;
    /// <summary>IRCv3 <c>msgid</c> tag, if any.</summary>
    public string? MsgId { get; } = msgId;
    /// <summary>True when the line arrived inside a <c>chathistory</c> batch (replayed history).</summary>
    public bool IsHistory { get; } = isHistory;
    /// <summary>True when the line was sent by our own nick.</summary>
    public bool IsSelf { get; } = isSelf;
    /// <summary>Full prefix of the sender (nick!user@host), when the line had one.</summary>
    public string? SourceMask { get; } = sourceMask;
}

public sealed class ChannelEventArgs(string channel, string nick) : EventArgs
{
    public string Channel { get; } = channel;
    public string Nick { get; } = nick;
}

/// <summary>The complete NAMES reply for a channel, with the entries as they arrived (prefixes included).</summary>
public sealed class NamesEventArgs(string channel, IReadOnlyList<string> names) : EventArgs
{
    public string Channel { get; } = channel;
    public IReadOnlyList<string> Names { get; } = names;
}

/// <summary>A channel or user mode change; <see cref="IsReply"/> when it came from 324/221 rather than a MODE line.</summary>
public sealed class ModeEventArgs(
    string target, string? setter, IReadOnlyList<ModeChange> changes, bool isChannel, bool isReply) : EventArgs
{
    public string Target { get; } = target;
    public string? Setter { get; } = setter;
    public IReadOnlyList<ModeChange> Changes { get; } = changes;
    public bool IsChannel { get; } = isChannel;
    public bool IsReply { get; } = isReply;
}

public sealed class PartEventArgs(string channel, string nick, string? reason) : EventArgs
{
    public string Channel { get; } = channel;
    public string Nick { get; } = nick;
    public string? Reason { get; } = reason;
}

public sealed class KickEventArgs(string channel, string kicker, string nick, string? reason) : EventArgs
{
    public string Channel { get; } = channel;
    public string Kicker { get; } = kicker;
    /// <summary>The nick that was kicked.</summary>
    public string Nick { get; } = nick;
    public string? Reason { get; } = reason;
}

public sealed class InviteEventArgs(string inviter, string? inviterMask, string nick, string channel) : EventArgs
{
    public string Inviter { get; } = inviter;
    public string? InviterMask { get; } = inviterMask;
    /// <summary>The invited nick (normally ourselves).</summary>
    public string Nick { get; } = nick;
    public string Channel { get; } = channel;
}

/// <summary>A CTCP request or reply other than ACTION. The client never answers it; that is up to the app.</summary>
public sealed class CtcpEventArgs(
    string sender, string? senderMask, string target, string command, string args,
    bool isReply, bool isSelf, bool isHistory) : EventArgs
{
    public string Sender { get; } = sender;
    public string? SenderMask { get; } = senderMask;
    public string Target { get; } = target;
    public string Command { get; } = command;
    public string Args { get; } = args;
    /// <summary>True when it arrived in a NOTICE (a reply to a request).</summary>
    public bool IsReply { get; } = isReply;
    public bool IsSelf { get; } = isSelf;
    public bool IsHistory { get; } = isHistory;
}

/// <summary>A server numeric the client does not consume itself.</summary>
public sealed class NumericEventArgs(IrcMessage message) : EventArgs
{
    public IrcMessage Message { get; } = message;
    public int Code { get; } = int.Parse(message.Command, System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class AwayEventArgs(string nick, bool isAway, string? message, bool isSelf) : EventArgs
{
    public string Nick { get; } = nick;
    public bool IsAway { get; } = isAway;
    public string? Message { get; } = message;
    public bool IsSelf { get; } = isSelf;
}

public sealed class QuitEventArgs(string nick, string? reason, IReadOnlyList<string>? channels = null) : EventArgs
{
    public string Nick { get; } = nick;
    public string? Reason { get; } = reason;
    /// <summary>Joined channels the user was in when they quit.</summary>
    public IReadOnlyList<string> Channels { get; } = channels ?? [];
}

public sealed class NickChangeEventArgs(string oldNick, string newNick) : EventArgs
{
    public string OldNick { get; } = oldNick;
    public string NewNick { get; } = newNick;
}

public sealed class TopicEventArgs(string channel, string topic) : EventArgs
{
    public string Channel { get; } = channel;
    public string Topic { get; } = topic;
}

public sealed class UserListEventArgs(string channel) : EventArgs
{
    public string Channel { get; } = channel;
}

public sealed class ServerNoticeEventArgs(string text) : EventArgs
{
    public string Text { get; } = text;
}

public sealed class ConnectionStateEventArgs(ConnectionState state, string? detail = null, Exception? error = null) : EventArgs
{
    public ConnectionState State { get; } = state;
    public string? Detail { get; } = detail;
    /// <summary>
    /// What ended or prevented the connection, when known: a socket or TLS error (<see cref="TlsFailureException"/>,
    /// <see cref="ConnectTimeoutException"/>…) or an <see cref="IrcRegistrationException"/>.
    /// </summary>
    public Exception? Error { get; } = error;
}

/// <summary>Something about the registration worth telling the user.</summary>
public enum IrcProblem
{
    /// <summary>SASL credentials are set and the server answered 902/904-907.</summary>
    SaslFailed,
    /// <summary>SASL credentials are set but the server does not offer the <c>sasl</c> capability.</summary>
    SaslNotOffered,
}

public sealed class IrcProblemEventArgs(IrcProblem kind, int? code, string? text) : EventArgs
{
    public IrcProblem Kind { get; } = kind;
    /// <summary>The numeric that told it, when there was one.</summary>
    public int? Code { get; } = code;
    /// <summary>The server's own words, when there were any.</summary>
    public string? Text { get; } = text;
}

public enum IrcRegistrationFailure
{
    /// <summary>No RPL_WELCOME within <see cref="IrcConnectionOptions.RegistrationTimeout"/>.</summary>
    Timeout,
    /// <summary>The server refused the nick as invalid (432): retrying with it cannot work.</summary>
    ErroneousNick,
    /// <summary>Nothing came from the server for too long (<see cref="IrcClient.Abort"/> by the app).</summary>
    NoResponse,
}

/// <summary>The client ended the connection itself because the registration or the connection could not go on.</summary>
public sealed class IrcRegistrationException(IrcRegistrationFailure failure, string message, string? nick = null) : Exception(message)
{
    public IrcRegistrationFailure Failure { get; } = failure;
    /// <summary>The refused nick, for <see cref="IrcRegistrationFailure.ErroneousNick"/>.</summary>
    public string? Nick { get; } = nick;
}

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Registering,
    Registered,
    Failed,
}
