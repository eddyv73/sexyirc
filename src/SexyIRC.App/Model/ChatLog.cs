using System.Text;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>
/// Local chat log: one UTF-8 text file per network, channel and day (<c>logs/&lt;red&gt;/&lt;canal&gt;/AAAA-MM-DD.log</c>).
/// Each file starts with a header carrying the UTC offset its times are written in, and keeps that offset for good.
/// Never throws: an I/O failure is reported once per instance and the line is dropped.
/// </summary>
public sealed class ChatLog
{
    public const int TailLines = 200;
    const int TailBytes = 256 * 1024;
    const int HeaderBytes = 512;
    const int MaxName = 100;
    static readonly UTF8Encoding Utf8 = new(false);
    internal static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "con", "prn", "aux", "nul", "conin$", "conout$", "clock$",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9", "com\u00B9", "com\u00B2", "com\u00B3",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9", "lpt\u00B9", "lpt\u00B2", "lpt\u00B3",
    };

    readonly TimeZoneInfo _zone;
    readonly Action<string, Exception> _onError;
    readonly object _gate = new();
    readonly Dictionary<string, TimeSpan> _offsets = new();
    readonly Dictionary<string, HashSet<(long, string, string)>> _keys = new();
    bool _reported;

    public ChatLog(string root, TimeZoneInfo? zone = null, Action<string, Exception>? onError = null)
    {
        Root = root;
        _zone = zone ?? TimeZoneInfo.Local;
        _onError = onError ?? ((ctx, ex) => CrashLog.Write(ctx, ex));
    }

    public static string DefaultRoot => Path.Combine(Path.GetDirectoryName(NetworkConfig.ConfigPath)!, "logs");

    public string Root { get; }

    /// <summary>Channels and private chats, except services, multi-target pseudo-chats (see <see cref="IrcTargets"/>) and DCC chats.</summary>
    public static bool IsLogged(Buffer b) =>
        b.Kind == BufferKind.Channel
        || (b.Kind == BufferKind.Query
            && !b.Name.Contains(',')
            && !IrcTargets.IsServices(b.Name)
            && !b.IsDccChat);

    public static bool ShouldLog(BufferLine l) => !l.FromLog && !l.NoLog && l.Kind != LineKind.System;

    public static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) || "#&+-_.".Contains(c) ? c : '_');
        if (sb.Length == 0) return "_";
        if (sb[0] == '.') sb[0] = '_';
        string s = sb.ToString();
        if (Reserved.Contains(s)) s = "_" + s;
        return s.Length > MaxName ? s[..MaxName] : s;
    }

    public string PathFor(string network, string buffer, DateOnly day) =>
        Path.Combine(Root, SafeName(network), SafeName(buffer), day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log");

    DateOnly DayOf(BufferLine line) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(line.Time, _zone).DateTime);

    public void Append(string network, string buffer, BufferLine line)
    {
        if (!ShouldLog(line)) return;
        line = Clean(line);
        if (line.Kind is LineKind.Message or LineKind.Notice or LineKind.Action && line.Nick.Length == 0) return;
        try
        {
            lock (_gate)
            {
                string path = PathFor(network, buffer, DayOf(line));
                bool isNew = !File.Exists(path);
                TimeSpan offset;
                if (isNew)
                {
                    OwnerOnly.CreateDirectory(Path.GetDirectoryName(path)!);
                    offset = _zone.GetUtcOffset(line.Time);
                    _offsets[path] = offset;
                    _keys.Remove(path);
                }
                else offset = OffsetOf(path);

                var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly.FileMode;
                using (var fs = new FileStream(path, options))
                using (var w = new StreamWriter(fs, Utf8))
                {
                    if (isNew) w.Write(LineText.LogHeader(network, buffer, offset) + "\n");
                    w.Write(LineText.ForLog(line, offset) + "\n");
                }
                if (_keys.TryGetValue(path, out var set) && KeyOf(line, offset) is { } key) set.Add(key);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_reported) return;
            _reported = true;
            _onError("ChatLog", ex);
        }
    }

    public IReadOnlyList<BufferLine> Tail(string network, string buffer, int max = TailLines)
    {
        var found = new List<BufferLine>();   // newest first
        try
        {
            lock (_gate)
            {
                string dir = Path.GetDirectoryName(PathFor(network, buffer, default))!;
                if (!Directory.Exists(dir)) return [];
                var files = Directory.GetFiles(dir, "*.log");
                Array.Sort(files, StringComparer.Ordinal);
                for (int f = files.Length - 1; f >= 0 && found.Count < max; f--)
                {
                    TimeSpan offset = OffsetOf(files[f]);
                    var lines = ReadEnd(files[f]);
                    for (int i = lines.Count - 1; i >= 0 && found.Count < max; i--)
                        if (LineText.ParseLog(lines[i], offset) is { } parsed) found.Add(parsed);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        found.Reverse();
        return found;
    }

    public bool Contains(string network, string buffer, BufferLine line)
    {
        try
        {
            lock (_gate)
            {
                string path = PathFor(network, buffer, DayOf(line));
                if (!_keys.TryGetValue(path, out var set))
                {
                    if (!File.Exists(path)) return false;
                    TimeSpan fileOffset = OffsetOf(path);
                    set = new HashSet<(long, string, string)>();
                    foreach (string l in File.ReadLines(path, Utf8))
                        if (LineText.ParseLog(l, fileOffset) is { } p) set.Add((p.Time.ToUnixTimeSeconds(), p.Nick, p.Text));
                    _keys[path] = set;
                }
                return KeyOf(Clean(line), OffsetOf(path)) is { } key && set.Contains(key);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Key as it reads back from the file (round trip), so events compare the same way as messages.</summary>
    static (long, string, string)? KeyOf(BufferLine line, TimeSpan offset) =>
        LineText.ParseLog(LineText.ForLog(line, offset), offset) is { } p ? (p.Time.ToUnixTimeSeconds(), p.Nick, p.Text) : null;

    /// <summary>One log line must stay one line: CR, LF and NUL never reach the file.</summary>
    static BufferLine Clean(BufferLine l) => l with { Nick = Strip(l.Nick), Text = Strip(l.Text) };

    static string Strip(string s) => s.IndexOfAny(['\r', '\n', '\0']) < 0 ? s : s.Replace("\r", "").Replace("\n", "").Replace("\0", "");

    /// <summary>The offset of an existing day file, from its header (cached); the current zone's when it has none.</summary>
    TimeSpan OffsetOf(string path)
    {
        if (_offsets.TryGetValue(path, out var cached)) return cached;
        TimeSpan offset = _zone.BaseUtcOffset;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[HeaderBytes];
            int n = fs.Read(buf, 0, buf.Length);
            string head = Utf8.GetString(buf, 0, n);
            int nl = head.IndexOf('\n');
            if (nl >= 0 && LineText.TryParseOffset(head[..nl].TrimEnd('\r'), out var parsed)) offset = parsed;
            else offset = _zone.GetUtcOffset(DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return offset; }
        _offsets[path] = offset;
        return offset;
    }

    /// <summary>The complete lines in the last <see cref="TailBytes"/> of a file (a cut first line is dropped).</summary>
    static List<string> ReadEnd(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long start = Math.Max(0, fs.Length - TailBytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[fs.Length - start];
        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n <= 0) break;
            read += n;
        }
        var lines = Utf8.GetString(buf, 0, read).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (start > 0 && lines.Count > 0) lines.RemoveAt(0);
        return lines;
    }
}
