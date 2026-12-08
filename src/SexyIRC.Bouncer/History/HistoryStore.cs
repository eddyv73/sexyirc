using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer.History;

/// <summary>
/// File-based message history: one append-only log per network, target and UTC day at
/// <c>&lt;root&gt;/&lt;network&gt;/&lt;target&gt;/&lt;yyyy-MM-dd&gt;.log</c>, one IRC line per message.
/// Target names are lower-cased (invariant); unsafe path characters are escaped as <c>%XX</c>.
/// Appends are deduplicated against an in-memory index of the recent days of each target, rebuilt lazily
/// from disk: a message with a <c>msgid</c> only against other msgids; one without, against the same
/// time + prefix + command + every parameter — unless its time was stamped by the bouncer itself
/// (a network re-send always carries the server's time, so a bouncer stamp can only collide by chance).
/// Safe for concurrent appends and reads from several threads within one process.
/// </summary>
public sealed class HistoryStore(string root)
{
    public const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const string DayFormat = "yyyy-MM-dd";
    private const string Extension = ".log";

    private readonly string _root = Path.GetFullPath(root);

    /// <summary>Day files are created owner-only (600) on Unix: history holds private conversations.</summary>
    private static readonly FileStreamOptions AppendOptions = CreateAppendOptions();

    private static FileStreamOptions CreateAppendOptions()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Append,
            Access = FileAccess.Write,
            Share = FileShare.ReadWrite | FileShare.Delete,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly.FileMode;
        return options;
    }
    private readonly ConcurrentDictionary<string, TargetState> _targets = new(StringComparer.Ordinal);

    /// <summary>Number of day indexes built from disk so far (for tests).</summary>
    internal int IndexLoads => _targets.Values.Sum(t => t.Loads);

    /// <summary>
    /// Stores <paramref name="message"/> (adding a UTC <c>time</c> tag if missing, normalising it otherwise).
    /// Returns false, without writing, if it duplicates an already stored message.
    /// <paramref name="stampedByBouncer"/>: the <c>time</c> tag was added by the bouncer (not the server), so
    /// identical lines in the same millisecond are distinct messages and are not deduplicated by content.
    /// </summary>
    public bool Append(string network, string target, IrcMessage message, bool stampedByBouncer = false)
    {
        ArgumentNullException.ThrowIfNull(message);
        string dir = TargetDir(network, target);

        var (stamped, time, addedTime) = EnsureTime(message);
        bool dedupeByContent = !stampedByBouncer && !addedTime;
        DateOnly day = DateOnly.FromDateTime(time.UtcDateTime);
        string timeTag = stamped.Tags["time"]!;
        string? msgId = stamped.Tags.TryGetValue("msgid", out var id) && !string.IsNullOrEmpty(id) ? id : null;
        string key = DedupeKey(timeTag, stamped);

        string line = IrcMessageFormatter.Format(stamped).Replace('\r', ' ').Replace('\n', ' ') + "\n";
        byte[] bytes = Encoding.UTF8.GetBytes(line);

        var state = _targets.GetOrAdd(dir, _ => new TargetState());
        lock (state)
        {
            // Keep the message's day and the day before loaded so msgid duplicates across midnight are caught.
            var index = state.Load(dir, day);
            var previous = state.Load(dir, day.AddDays(-1));
            if (msgId is not null)
            {
                if (index.MsgIds.Contains(msgId) || previous.MsgIds.Contains(msgId)) return false;
            }
            else if (dedupeByContent && index.Keys.Contains(key))
            {
                return false;
            }

            OwnerOnly.CreateDirectory(dir);
            string path = DayFile(dir, day);
            if (!index.TailChecked)
            {
                // A crash mid-write can leave a partial last line; appending after it would merge
                // the fragment into the new message's line, so cut it off before the first write.
                TruncateTornTail(path);
                index.TailChecked = true;
            }
            using (var fs = new FileStream(path, AppendOptions))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }

            if (msgId is not null) index.MsgIds.Add(msgId);
            else index.Keys.Add(key);
            state.KeepDaysAround(day);
            return true;
        }
    }

    /// <summary>Messages with a time strictly after <paramref name="since"/>, in chronological order.</summary>
    public IReadOnlyList<IrcMessage> ReadSince(string network, string target, DateTimeOffset since)
    {
        string dir = TargetDir(network, target);
        DateOnly firstDay = DateOnly.FromDateTime(since.UtcDateTime);
        var result = new List<IrcMessage>();
        foreach (var (day, path) in DayFiles(dir))
        {
            if (day < firstDay) continue;
            result.AddRange(ReadFile(path).Where(e => e.Time > since).Select(e => e.Message));
        }
        return result;
    }

    /// <summary>The last <paramref name="count"/> messages, in chronological order.</summary>
    public IReadOnlyList<IrcMessage> ReadLast(string network, string target, int count)
    {
        if (count <= 0) return [];
        string dir = TargetDir(network, target);
        var chunks = new List<List<IrcMessage>>();
        int total = 0;
        foreach (var (_, path) in Enumerable.Reverse(DayFiles(dir)))
        {
            var messages = ReadFile(path).Select(e => e.Message).ToList();
            chunks.Add(messages);
            total += messages.Count;
            if (total >= count) break;
        }
        chunks.Reverse();
        var all = chunks.SelectMany(c => c).ToList();
        return all.Count > count ? all.GetRange(all.Count - count, count) : all;
    }

    /// <summary>The (unescaped, lower-case) targets that have history on <paramref name="network"/>.</summary>
    public IReadOnlyList<string> Targets(string network)
    {
        string netDir = Path.Combine(_root, EscapeSegment(network));
        if (!Directory.Exists(netDir)) return [];
        return Directory.GetDirectories(netDir)
            .Where(d => Directory.EnumerateFiles(d, "*" + Extension).Any())
            .Select(d => UnescapeSegment(Path.GetFileName(d)))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Deletes every day file whose UTC day is before the UTC day of <paramref name="olderThan"/>.</summary>
    public void Prune(DateTimeOffset olderThan)
    {
        if (!Directory.Exists(_root)) return;
        DateOnly cutoff = DateOnly.FromDateTime(olderThan.UtcDateTime);
        foreach (string netDir in Directory.GetDirectories(_root))
        foreach (string dir in Directory.GetDirectories(netDir))
        {
            var state = _targets.GetOrAdd(dir, _ => new TargetState());
            lock (state)
            {
                foreach (var (day, path) in DayFiles(dir))
                    if (day < cutoff) File.Delete(path);
                state.Forget(day => day < cutoff);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
    }

    // ---- helpers ----

    private string TargetDir(string network, string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(network);
        ArgumentException.ThrowIfNullOrEmpty(target);
        return Path.Combine(_root, EscapeSegment(network), EscapeSegment(target.ToLowerInvariant()));
    }

    private static string DayFile(string dir, DateOnly day) =>
        Path.Combine(dir, day.ToString(DayFormat, CultureInfo.InvariantCulture) + Extension);

    /// <summary>Truncates <paramref name="path"/> after its last '\n', dropping an incomplete trailing line.</summary>
    private static void TruncateTornTail(string path)
    {
        if (!File.Exists(path)) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        long end = fs.Length;
        var buffer = new byte[4096];
        while (end > 0)
        {
            int size = (int)Math.Min(buffer.Length, end);
            fs.Position = end - size;
            fs.ReadExactly(buffer, 0, size);
            int nl = Array.LastIndexOf(buffer, (byte)'\n', size - 1, size);
            if (nl >= 0)
            {
                long keep = end - size + nl + 1;
                if (keep != fs.Length) { fs.SetLength(keep); fs.Flush(flushToDisk: true); }
                return;
            }
            end -= size;
        }
        if (fs.Length > 0) { fs.SetLength(0); fs.Flush(flushToDisk: true); }
    }

    /// <summary>Day files of a target directory, oldest first.</summary>
    private static List<(DateOnly Day, string Path)> DayFiles(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        var files = new List<(DateOnly, string)>();
        foreach (string path in Directory.GetFiles(dir, "*" + Extension))
        {
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), DayFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                files.Add((day, path));
        }
        files.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return files;
    }

    /// <summary>
    /// Reads the complete lines of a day file, sorted (stably) by time. A trailing line without
    /// its '\n' is still being written by a concurrent append and is skipped.
    /// </summary>
    private static List<(DateTimeOffset Time, IrcMessage Message)> ReadFile(string path)
    {
        string content;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            content = reader.ReadToEnd();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];   // pruned concurrently
        }

        var entries = new List<(DateTimeOffset, IrcMessage)>();
        int start = 0;
        int nl;
        while ((nl = content.IndexOf('\n', start)) >= 0)
        {
            string line = content[start..nl];
            start = nl + 1;
            if (line.Length == 0) continue;
            IrcMessage message;
            try { message = IrcMessageParser.Parse(line); }
            catch (Exception) { continue; }   // corrupt line: skip rather than fail the whole replay
            if (message.Command.Length == 0) continue;
            if (!message.Tags.TryGetValue("time", out var t) || !TryParseTime(t, out var time)) continue;
            entries.Add((time, message));
        }
        return entries.OrderBy(e => e.Item1).ToList();
    }

    /// <summary>The message with a normalised <c>time</c> tag; Added is true when the time had to be invented.</summary>
    private static (IrcMessage Message, DateTimeOffset Time, bool Added) EnsureTime(IrcMessage message)
    {
        bool added = false;
        if (!message.Tags.TryGetValue("time", out var existing) || !TryParseTime(existing, out var time))
        {
            time = DateTimeOffset.UtcNow;
            added = true;
        }
        string formatted = time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
        if (existing == formatted) return (message, time, added);

        var tags = new Dictionary<string, string?>(message.Tags) { ["time"] = formatted };
        var stamped = new IrcMessage
        {
            Tags = tags,
            Prefix = message.Prefix,
            Command = message.Command,
            Parameters = message.Parameters,
        };
        // Re-parse the formatted value so the stored time has millisecond precision like the tag.
        return (stamped, DateTimeOffset.Parse(formatted, CultureInfo.InvariantCulture), added);
    }

    private static bool TryParseTime(string? value, out DateTimeOffset time) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);

    private static string DedupeKey(string time, IrcMessage m) =>
        string.Join('\0', [time, m.Prefix ?? "", m.Command, .. m.Parameters]);

    /// <summary>
    /// Makes a single, reversible path segment: escapes <c>/ \ : * ? " &lt; &gt; |</c>, <c>%</c>
    /// (so the escaping is reversible), control characters and dots forming <c>..</c> or a lone <c>.</c>.
    /// </summary>
    internal static string EscapeSegment(string name)
    {
        var sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool dotRisk = c == '.' && (name.Length == 1
                || (i > 0 && name[i - 1] == '.') || (i + 1 < name.Length && name[i + 1] == '.'));
            if (c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '%' || c < 0x20 || c == 0x7F || dotRisk)
                sb.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string UnescapeSegment(string segment)
    {
        var sb = new StringBuilder(segment.Length);
        for (int i = 0; i < segment.Length; i++)
        {
            if (segment[i] == '%' && i + 2 < segment.Length
                && int.TryParse(segment.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
            {
                sb.Append((char)code);
                i += 2;
            }
            else sb.Append(segment[i]);
        }
        return sb.ToString();
    }

    /// <summary>Per-target lock object and dedupe index (one entry per loaded UTC day).</summary>
    private sealed class TargetState
    {
        private readonly Dictionary<DateOnly, DayIndex> _days = new();

        public int Loads { get; private set; }

        public DayIndex Load(string dir, DateOnly day)
        {
            if (_days.TryGetValue(day, out var index)) return index;
            index = new DayIndex();
            Loads++;
            string path = DayFile(dir, day);
            if (File.Exists(path))
            {
                foreach (var (_, m) in ReadFile(path))
                {
                    if (m.Tags.TryGetValue("msgid", out var id) && !string.IsNullOrEmpty(id)) index.MsgIds.Add(id);
                    else index.Keys.Add(DedupeKey(m.Tags["time"]!, m));
                }
            }
            _days[day] = index;
            return index;
        }

        /// <summary>
        /// Keeps in memory only the current UTC day and the one before it (the last 24 h), widened to
        /// include <paramref name="appendedDay"/>. Anchored on the clock, not on the newest indexed day,
        /// so one far-future <c>time</c> tag cannot push today's index out on every append.
        /// </summary>
        public void KeepDaysAround(DateOnly appendedDay)
        {
            DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
            DateOnly from = (appendedDay < today ? appendedDay : today).AddDays(-1);
            DateOnly to = appendedDay > today ? appendedDay : today;
            Forget(d => d < from || d > to);
        }

        public void Forget(Func<DateOnly, bool> predicate)
        {
            foreach (var day in _days.Keys.Where(predicate).ToList()) _days.Remove(day);
        }
    }

    private sealed class DayIndex
    {
        public HashSet<string> MsgIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether the day file's tail has been checked for a torn line since this index was built.</summary>
        public bool TailChecked { get; set; }
    }
}
