namespace SexyIRC.Core.Irc;

/// <summary>
/// A parsed IRC protocol line (RFC 1459 / RFC 2812 plus IRCv3 message tags).
/// Format: [@tags] [:prefix] COMMAND [params...] [:trailing]
/// </summary>
public sealed class IrcMessage
{
    /// <summary>IRCv3 message tags (may be empty).</summary>
    public IReadOnlyDictionary<string, string?> Tags { get; init; } = new Dictionary<string, string?>();

    /// <summary>Raw prefix without the leading ':' (server name or nick!user@host). Null if absent.</summary>
    public string? Prefix { get; init; }

    /// <summary>The command or 3-digit numeric reply. Always upper-cased for letter commands.</summary>
    public required string Command { get; init; }

    /// <summary>All parameters, including the trailing parameter as the last element.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = Array.Empty<string>();

    /// <summary>The original raw line as received (without CR/LF).</summary>
    public string Raw { get; init; } = string.Empty;

    /// <summary>Nick portion of the prefix (text before '!'), or the whole prefix if no '!'.</summary>
    public string? SourceNick
    {
        get
        {
            if (string.IsNullOrEmpty(Prefix)) return null;
            int bang = Prefix.IndexOf('!');
            return bang >= 0 ? Prefix[..bang] : Prefix;
        }
    }

    /// <summary>Whether <see cref="Command"/> is a 3-digit numeric reply.</summary>
    public bool IsNumeric => Command.Length == 3 && Command.All(char.IsAsciiDigit);

    public string? GetParam(int index) =>
        index >= 0 && index < Parameters.Count ? Parameters[index] : null;

    public override string ToString() => Raw;
}
