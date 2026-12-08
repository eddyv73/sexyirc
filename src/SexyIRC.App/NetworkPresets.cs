namespace SexyIRC.App;

/// <summary>A well-known network the add dialog can fill in: server, port, TLS and whether its certificate is not verified.</summary>
public sealed record NetworkPreset(string Name, string Host, int Port, bool Tls, bool AllowInvalidCertificate = false);

/// <summary>
/// The well-known networks of the add dialog. Ports and TLS were measured with <c>openssl s_client</c> (2026-11-27):
/// QuakeNet and Undernet offer no TLS on 6697 (they go plain on 6667), and EFnet's TLS certificate is self-signed, so
/// its preset does not verify it (the connection is still encrypted).
/// </summary>
public static class NetworkPresets
{
    public static IReadOnlyList<NetworkPreset> All { get; } =
    [
        new("Libera.Chat", "irc.libera.chat", 6697, true),
        new("OFTC", "irc.oftc.net", 6697, true),
        new("EFnet", "irc.efnet.org", 6697, true, AllowInvalidCertificate: true),
        new("IRCnet", "irc.ircnet.com", 6697, true),
        new("Rizon", "irc.rizon.net", 6697, true),
        new("QuakeNet", "irc.quakenet.org", 6667, false),
        new("Undernet", "irc.undernet.org", 6667, false),
        new("DALnet", "irc.dal.net", 6697, true),
        new("hackint", "irc.hackint.org", 6697, true),
        new("tilde.chat", "irc.tilde.chat", 6697, true),
    ];
}
