using System.Globalization;

namespace SexyIRC.App.Model;

/// <summary>What <c>/connect</c> asks for: a server to join without saving it as a network.</summary>
public sealed record ConnectRequest(string Host, int Port, bool Tls, string? Nick, IReadOnlyList<string> Join);

public static class ConnectCommand
{
    private const int MaxNickLength = 64;

    /// <summary>
    /// "host [puerto] [-tls] [-nick n] [-join #c]": options in any order, -join repeatable or with commas. The port
    /// defaults to 6667 (6697 with -tls). Empty input gives false with a null <paramref name="error"/> (show the usage);
    /// a host, nick or channel that would break an IRC line is refused like any other mistake.
    /// </summary>
    public static bool TryParse(string args, out ConnectRequest request, out string? error)
    {
        request = new ConnectRequest("", 0, false, null, []);
        error = null;
        var tokens = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return false;

        string? host = null;
        int? port = null;
        bool tls = false;
        string? nick = null;
        var join = new List<string>();
        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (t.StartsWith('-'))
            {
                switch (t.ToLowerInvariant())
                {
                    case "-tls":
                        tls = true;
                        break;
                    case "-nick" or "-join":
                        {
                            string option = t.ToLowerInvariant();
                            if (i + 1 >= tokens.Length || tokens[i + 1].StartsWith('-')) { error = $"falta el valor de {option}"; return false; }
                            string value = tokens[++i];
                            if (option == "-nick")
                            {
                                if (!ValidNick(value)) { error = $"nick no válido: {value}"; return false; }
                                nick = value;
                            }
                            else
                            {
                                foreach (var ch in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                                {
                                    if (!ValidChannel(ch)) { error = $"canal no válido: {ch}"; return false; }
                                    join.Add(ch);
                                }
                            }
                            break;
                        }
                    default:
                        error = $"opción desconocida: {t}";
                        return false;
                }
            }
            else if (host is null)
            {
                if (!ValidHost(t)) { error = $"servidor no válido: {t}"; return false; }
                host = t;
            }
            else if (port is null)
            {
                if (!int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p is < 1 or > 65535)
                {
                    error = $"puerto no válido: {t}";
                    return false;
                }
                port = p;
            }
            else
            {
                error = $"sobra: {t}";
                return false;
            }
        }
        if (host is null) { error = "falta el servidor"; return false; }

        request = new ConnectRequest(host, port ?? (tls ? 6697 : 6667), tls, nick, join);
        return true;
    }

    private static bool NoControl(string s) => s.All(c => c > ' ' && c != '\u007f');

    private static bool ValidHost(string h) => NoControl(h) && h.IndexOfAny([',', ':', '/', '@']) < 0 && h.Length <= 255;

    private static bool ValidNick(string n) => n.Length <= MaxNickLength && NoControl(n)
        && n.IndexOf(',') < 0 && n[0] is not ('#' or ':' or '&' or '+' or '!');

    private static bool ValidChannel(string c) => c.Length is > 1 and <= 200 && c[0] is '#' or '&' or '+' or '!' && NoControl(c);
}
