namespace SexyIRC.App.Model.Scripts;

/// <summary>An IRC event for scripts, copied on the IRC thread; Fields become the JS event object (plus "network").</summary>
/// <remarks>
/// Type is one of <see cref="Types"/>. message: target, nick, text, action, private · notice: target, nick, text ·
/// join: channel, nick, self · part: channel, nick, reason, self · quit: nick, reason · kick: channel, nick (who
/// kicks), kicked, reason · nick: nick, newNick, self · connect: — · disconnect: reason. The target of a private
/// message or notice to us is our own nick, not the sender. Values are strings, bools or null.
/// </remarks>
public sealed record ScriptEvent(string Type, IReadOnlyDictionary<string, object?> Fields)
{
    public static IReadOnlyList<string> Types { get; } =
        ["message", "notice", "join", "part", "quit", "kick", "nick", "connect", "disconnect"];
}
