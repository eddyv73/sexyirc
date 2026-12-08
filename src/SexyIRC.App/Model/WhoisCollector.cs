using System.Globalization;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

public sealed record WhoisBlock(string Nick, IReadOnlyList<string> Lines);

/// <summary>Gathers the numerics of a WHOIS reply into one readable block per nick.</summary>
public sealed class WhoisCollector
{
    private static readonly HashSet<int> Codes = [301, 307, 311, 312, 313, 317, 318, 319, 320, 330, 338, 378, 379, 671, 276];

    private readonly Dictionary<string, List<string>> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forgets unfinished WHOIS replies (the connection ended before their 318).</summary>
    public void Clear() => _open.Clear();

    public static bool IsWhois(int code) => Codes.Contains(code);

    /// <summary>Adds a reply; returns the finished block at 318 (or at once for a lone 301).</summary>
    public WhoisBlock? Add(IrcMessage m)
    {
        string nick = m.GetParam(1) ?? "";
        string text = m.Parameters.Count > 0 ? m.Parameters[^1] : "";
        if (m.Command == "318")
        {
            if (_open.Remove(nick, out var done)) return new WhoisBlock(nick, done);
            return new WhoisBlock(nick, [$"whois de {nick}: sin datos"]);
        }
        // An away reply outside a WHOIS comes from messaging an away user.
        if (m.Command == "301" && !_open.ContainsKey(nick))
            return new WhoisBlock(nick, [$"{nick} está ausente: {text}"]);

        if (m.Command == "311") _open[nick] = []; // a new WHOIS starts clean
        string? line = m.Command switch
        {
            "311" => $"{nick} · {m.GetParam(2)}@{m.GetParam(3)} · {text}",
            "312" => $"servidor: {m.GetParam(2)} ({text})",
            "319" => $"canales: {text}",
            "330" => $"cuenta: {m.GetParam(2)}",
            "317" => Idle(m),
            "301" => $"ausente: {text}",
            "671" => "conexión segura (TLS)",
            "313" => "operador de IRC",
            "307" => "nick registrado",
            "338" => $"host real: {m.GetParam(2)}",
            "276" => $"certificado: {text}",
            _ => text, // 320, 378, 379
        };
        if (!_open.TryGetValue(nick, out var lines)) _open[nick] = lines = [];
        lines.Add(line!);
        return null;
    }

    private static string Idle(IrcMessage m)
    {
        if (!long.TryParse(m.GetParam(2), NumberStyles.None, CultureInfo.InvariantCulture, out long secs)) secs = 0;
        string idle = secs < 60 ? $"{secs} s"
            : secs < 3600 ? $"{secs / 60} min"
            : $"{secs / 3600} h {secs % 3600 / 60} min";
        string line = $"inactivo: {idle}";
        if (long.TryParse(m.GetParam(3), NumberStyles.None, CultureInfo.InvariantCulture, out long signon)
            && signon <= 253402300799) // 9999-12-31, the largest FromUnixTimeSeconds accepts
            line += $" · conectado desde {DateTimeOffset.FromUnixTimeSeconds(signon).ToLocalTime():yyyy-MM-dd HH:mm}";
        return line;
    }
}
