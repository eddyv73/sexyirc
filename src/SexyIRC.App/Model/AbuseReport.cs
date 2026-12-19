using System.Globalization;

namespace SexyIRC.App.Model;

/// <summary>
/// An abuse report as a <c>mailto:</c> link to <see cref="AppInfo.SupportEmail"/>: network, buffer, the reported nick,
/// the reason and the last lines that nick sent in the buffer (UTC). The user's mail app opens it; nothing is sent by
/// SexyIRC itself. The encoded body stays under <see cref="MaxBody"/> characters (oldest lines dropped first) so every
/// mail app takes it.
/// </summary>
public static class AbuseReport
{
    public const string Subject = "SexyIRC: reporte de abuso";

    /// <summary>At most this many of the nick's lines go in the report.</summary>
    public const int MaxLines = 20;

    /// <summary>Longest URL-encoded body.</summary>
    public const int MaxBody = 1800;

    private const int MaxLineText = 200;
    private const int MaxReason = 300;
    private const string Unspecified = "(sin especificar)";

    /// <summary>The last <paramref name="max"/> messages, actions and notices <paramref name="nick"/> sent (oldest first).</summary>
    public static IReadOnlyList<BufferLine> LinesBy(IEnumerable<BufferLine> lines, string nick, int max = MaxLines) =>
        lines.Where(l => l is { Kind: LineKind.Message or LineKind.Action or LineKind.Notice, IsSelf: false }
                         && string.Equals(l.Nick, nick, StringComparison.OrdinalIgnoreCase))
            .TakeLast(max)
            .ToList();

    /// <summary>The report's <c>mailto:</c> link; <paramref name="nick"/> null or empty: a report with no nick (the user writes it).</summary>
    /// <param name="lines">The buffer's lines; only the nick's own are used.</param>
    public static string MailTo(string network, string buffer, string? nick, string? reason, IEnumerable<BufferLine> lines,
        string to = AppInfo.SupportEmail)
    {
        nick = string.IsNullOrWhiteSpace(nick) ? null : nick.Trim();
        reason = Clip((reason ?? "").Trim(), MaxReason);
        var said = nick is null ? [] : LinesBy(lines, nick).Select(Format).ToList();

        string encoded = Encode(Body(network, buffer, nick, reason, said));
        while (encoded.Length > MaxBody && said.Count > 0)
        {
            said.RemoveAt(0);                                    // the oldest goes first
            encoded = Encode(Body(network, buffer, nick, reason, said));
        }
        while (encoded.Length > MaxBody && reason.Length > 0)
        {
            reason = reason[..(reason.Length / 2)];
            if (reason.Length > 0 && char.IsHighSurrogate(reason[^1])) reason = reason[..^1];
            encoded = Encode(Body(network, buffer, nick, reason, said));
        }
        return $"mailto:{to}?subject={Encode(Subject)}&body={encoded}";
    }

    /// <summary>The body of <see cref="MailTo"/>, before encoding.</summary>
    internal static string Body(string network, string buffer, string? nick, string reason, IReadOnlyList<string> said)
    {
        var b = new List<string>
        {
            $"reporte de abuso · SexyIRC {AppInfo.Version}",
            $"red: {network}",
            $"canal o buffer: {buffer}",
            $"nick reportado: {nick ?? Unspecified}",
            $"motivo: {(reason.Length > 0 ? reason : Unspecified)}",
            "",
        };
        if (nick is null) b.Add("describe aquí lo ocurrido (nick, canal y qué pasó):");
        else if (said.Count == 0) b.Add($"no hay líneas recientes de {nick} en este buffer.");
        else
        {
            b.Add($"últimas líneas de {nick} (UTC):");
            b.AddRange(said);
        }
        return string.Join("\r\n", b);
    }

    private static string Format(BufferLine l)
    {
        string time = l.Time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string text = Clip(l.Text.ReplaceLineEndings(" "), MaxLineText);
        return l.Kind switch
        {
            LineKind.Action => $"[{time}] * {l.Nick} {text}",
            LineKind.Notice => $"[{time}] -{l.Nick}- {text}",
            _ => $"[{time}] <{l.Nick}> {text}",
        };
    }

    private static string Clip(string s, int max)
    {
        if (s.Length <= max) return s;
        if (char.IsHighSurrogate(s[max - 1])) max--;         // never half an emoji
        return s[..max].TrimEnd() + "…";
    }

    private static string Encode(string s) => Uri.EscapeDataString(s);
}
