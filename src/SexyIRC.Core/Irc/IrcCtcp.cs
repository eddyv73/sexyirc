namespace SexyIRC.Core.Irc;

/// <summary>Parsing and formatting of CTCP payloads (text wrapped in \x01 markers).</summary>
public static class IrcCtcp
{
    private const char Marker = '\u0001';

    /// <summary>
    /// True for "\x01VERSION\x01" or "\x01PING 123" (the closing marker is optional); false for "\x01\x01" and plain text.
    /// <paramref name="command"/> is upper-cased; <paramref name="args"/> is "" when there are none.
    /// </summary>
    public static bool TryParse(string text, out string command, out string args)
    {
        command = args = "";
        if (text.Length < 2 || text[0] != Marker) return false;
        string body = text[1..];
        if (body.EndsWith(Marker)) body = body[..^1];
        if (body.Length == 0) return false;
        int space = body.IndexOf(' ');
        command = (space < 0 ? body : body[..space]).ToUpperInvariant();
        args = space < 0 ? "" : body[(space + 1)..];
        return command.Length > 0;
    }

    /// <summary>"\x01CMD args\x01", or "\x01CMD\x01" without arguments.</summary>
    public static string Format(string command, string? args) =>
        string.IsNullOrEmpty(args) ? $"{Marker}{command}{Marker}" : $"{Marker}{command} {args}{Marker}";
}
