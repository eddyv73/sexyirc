using System.Globalization;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Model;

/// <summary>Plain-text formats of a line: for the clipboard ("HH:mm body") and for the local log ("[date time] body").</summary>
public static class LineText
{
    const string Stamp = "yyyy-MM-dd HH:mm:ss";
    const string HeaderStart = "-- log de ";
    const string OffsetMark = "UTC";

    /// <summary>"&lt;alice&gt; hola", "* alice saluda", "-bob- aviso", "--&gt; alice entró a #lobby".</summary>
    public static string Body(BufferLine l) => l.Kind switch
    {
        LineKind.Message => $"<{l.Nick}> {l.Text}",
        LineKind.Action => $"* {l.Nick} {l.Text}",
        LineKind.Notice => $"-{l.Nick}- {l.Text}",
        _ => $"{BufferRows.NickColumn(l)} {l.Text}",
    };

    public static string ForCopy(BufferLine l, TimeZoneInfo? zone = null) =>
        $"{UiText.Clock(TimeZoneInfo.ConvertTime(l.Time, zone ?? TimeZoneInfo.Local))} {Body(l)}";

    public static string ForLog(BufferLine l, TimeSpan offset) =>
        $"[{l.Time.ToOffset(offset).ToString(Stamp, CultureInfo.InvariantCulture)}] {Body(l)}";

    public static string LogHeader(string network, string buffer, TimeSpan offset)
    {
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        TimeSpan abs = offset.Duration();
        return $"{HeaderStart}{buffer} en {network} · hora local {OffsetMark}{sign}{abs.Hours:00}:{abs.Minutes:00}";
    }

    public static bool TryParseOffset(string header, out TimeSpan offset)
    {
        offset = default;
        if (!header.StartsWith(HeaderStart, StringComparison.Ordinal)) return false;
        int at = header.LastIndexOf(OffsetMark, StringComparison.Ordinal);
        if (at < 0) return false;
        string tail = header[(at + OffsetMark.Length)..];
        if (tail.Length != 6 || (tail[0] != '+' && tail[0] != '-') || tail[3] != ':') return false;
        if (!int.TryParse(tail.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            || !int.TryParse(tail.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int m)
            || h > 14 || m > 59) return false;
        offset = new TimeSpan(h, m, 0);
        if (tail[0] == '-') offset = -offset;
        return true;
    }

    /// <summary>Reads one log line back; null when it is not a valid one (header, blank, garbled).</summary>
    public static BufferLine? ParseLog(string line, TimeSpan offset)
    {
        if (line.Length < Stamp.Length + 3 || line[0] != '[' || line[Stamp.Length + 1] != ']' || line[Stamp.Length + 2] != ' ') return null;
        if (!DateTime.TryParseExact(line.AsSpan(1, Stamp.Length), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        string body = line[(Stamp.Length + 3)..];
        if (body.Length == 0) return null;
        DateTimeOffset time;
        try { time = new DateTimeOffset(date, offset).ToUniversalTime(); }
        catch (ArgumentException) { return null; }

        BufferLine Make(LineKind kind, string nick, string text) => new(time, kind, nick, text, false, false, false, FromLog: true);

        if (body.StartsWith("--> ", StringComparison.Ordinal)) return Make(LineKind.Join, "", body[4..]);
        if (body.StartsWith("<-- ", StringComparison.Ordinal)) return Make(LineKind.Part, "", body[4..]);
        if (body.StartsWith("-- ", StringComparison.Ordinal)) return Make(LineKind.System, "", body[3..]);
        if (body.StartsWith("* ", StringComparison.Ordinal))
        {
            int sp = body.IndexOf(' ', 2);
            return sp < 0 ? Make(LineKind.Action, body[2..], "") : Make(LineKind.Action, body[2..sp], body[(sp + 1)..]);
        }
        if (body[0] == '-')
        {
            int end = body.IndexOf("- ", 1, StringComparison.Ordinal);
            if (end > 1) return Make(LineKind.Notice, body[1..end], body[(end + 2)..]);
        }
        if (body[0] == '<')
        {
            int end = body.IndexOf("> ", 1, StringComparison.Ordinal);
            if (end > 1) return Make(LineKind.Message, body[1..end], body[(end + 2)..]);
        }
        return null;
    }
}
