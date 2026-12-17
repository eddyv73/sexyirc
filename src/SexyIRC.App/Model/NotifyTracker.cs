namespace SexyIRC.App.Model;

public enum NotifyMode { Off, Monitor, Ison }

public sealed record NotifyChange(string Nick, bool Online);

/// <summary>Estado del aviso de una conexión; solo decide líneas a enviar y cambios. Hilo de UI.</summary>
public sealed class NotifyTracker
{
    public const int Chunk = 20;

    private readonly HashSet<string> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _wanted = new(StringComparer.OrdinalIgnoreCase);
    // ISON queries sent and not answered yet, oldest first: replies come back in order.
    private readonly Queue<List<string>> _pending = new();

    /// <summary>An ISON reply is expected.</summary>
    public bool HasPending => _pending.Count > 0;

    public NotifyMode Mode { get; private set; }
    public IReadOnlyCollection<string> Online => _online;

    /// <summary>"MONITOR + a,b" (in chunks) when it fits the server's limit, else the ISON lines of the first query.</summary>
    public IReadOnlyList<string> Start(IReadOnlyList<string> nicks, bool monitor, int monitorLimit)
    {
        Reset();
        SetWanted(nicks);
        if (monitor && (monitorLimit <= 0 || _wanted.Count <= monitorLimit))
        {
            Mode = NotifyMode.Monitor;
            return MonitorLines(nicks);
        }
        Mode = NotifyMode.Ison;
        return IsonLines(nicks);
    }

    /// <summary>ISON in chunks (older pending ones are forgotten); in Monitor, "MONITOR + …" only when <paramref name="refreshMonitor"/>.</summary>
    public IReadOnlyList<string> Poll(IReadOnlyList<string> nicks, bool refreshMonitor)
    {
        switch (Mode)
        {
            case NotifyMode.Ison:
                SetWanted(nicks);
                _pending.Clear();
                return IsonLines(nicks);
            case NotifyMode.Monitor when refreshMonitor:
                SetWanted(nicks);
                return MonitorLines(nicks);
            default:
                return [];
        }
    }

    /// <summary>
    /// Applies a 303 against the oldest pending chunk. A reply with a nick outside that chunk is somebody else's
    /// (another client sharing the connection, e.g. through ZNC): ignored without consuming the chunk.
    /// </summary>
    public IReadOnlyList<NotifyChange> OnIson(string reply)
    {
        if (_pending.Count == 0) return [];
        var chunk = _pending.Peek();
        var present = reply.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.ToLowerInvariant()).ToHashSet();
        if (present.Any(n => !chunk.Contains(n))) return [];
        _pending.Dequeue();
        var changes = new List<NotifyChange>();
        foreach (var nick in chunk)
        {
            if (!_wanted.Contains(nick)) continue;
            if (present.Contains(nick)) { if (_online.Add(nick)) changes.Add(new NotifyChange(nick, true)); }
            else if (_online.Remove(nick)) changes.Add(new NotifyChange(nick, false));
        }
        return changes;
    }

    /// <summary>730/731: "bob!u@h,carol".</summary>
    public IReadOnlyList<NotifyChange> OnMonitor(bool online, string targets)
    {
        var changes = new List<NotifyChange>();
        foreach (var target in targets.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int bang = target.IndexOf('!');
            string nick = (bang < 0 ? target : target[..bang]).ToLowerInvariant();
            if (!_wanted.Contains(nick)) continue;
            if (online ? _online.Add(nick) : _online.Remove(nick)) changes.Add(new NotifyChange(nick, online));
        }
        return changes;
    }

    /// <summary>734 (list full): switches to ISON and returns its lines.</summary>
    public IReadOnlyList<string> OnMonitorFull(IReadOnlyList<string> nicks)
    {
        if (Mode != NotifyMode.Monitor) return [];
        Mode = NotifyMode.Ison;
        SetWanted(nicks);
        _pending.Clear();
        return IsonLines(nicks);
    }

    public IReadOnlyList<string> Added(string nick)
    {
        nick = nick.ToLowerInvariant();
        if (!IsValidNick(nick)) return [];
        switch (Mode)
        {
            case NotifyMode.Monitor:
                _wanted.Add(nick);
                return [$"MONITOR + {nick}"];
            case NotifyMode.Ison:
                _wanted.Add(nick);
                _pending.Enqueue([nick]);
                return [$"ISON {nick}"];
            default:
                return [];
        }
    }

    public IReadOnlyList<string> Removed(string nick)
    {
        nick = nick.ToLowerInvariant();
        _wanted.Remove(nick);
        _online.Remove(nick);
        return Mode == NotifyMode.Monitor ? [$"MONITOR - {nick}"] : [];
    }

    /// <summary>Off, everything forgotten, nothing to announce.</summary>
    public void Stop()
    {
        Reset();
        _wanted.Clear();
        Mode = NotifyMode.Off;
    }

    private void Reset()
    {
        _online.Clear();
        _pending.Clear();
    }

    private void SetWanted(IReadOnlyList<string> nicks)
    {
        _wanted.Clear();
        foreach (var n in nicks) _wanted.Add(n.ToLowerInvariant());
    }

    /// <summary>Longest nick /notify accepts, and bytes of nicks per line (the IRC line limit is 512 with the command and CRLF).</summary>
    public const int MaxNickLength = 64;
    private const int LineBudget = 400;

    /// <summary>False for a nick that would break a line or is not a nick (empty, comma, space, '#' or ':' first, too long).</summary>
    public static bool IsValidNick(string nick) =>
        nick.Length is > 0 and <= MaxNickLength && nick.IndexOfAny([',', ' ']) < 0 && nick[0] is not ('#' or ':');

    // At most Chunk nicks and LineBudget bytes (separators included) per chunk.
    private static IEnumerable<List<string>> Chunks(IReadOnlyList<string> nicks)
    {
        var current = new List<string>();
        int bytes = 0;
        foreach (var n in nicks.Select(n => n.ToLowerInvariant()).Distinct())
        {
            int size = System.Text.Encoding.UTF8.GetByteCount(n) + 1;
            if (current.Count > 0 && (current.Count >= Chunk || bytes + size > LineBudget))
            {
                yield return current;
                current = [];
                bytes = 0;
            }
            current.Add(n);
            bytes += size;
        }
        if (current.Count > 0) yield return current;
    }

    private static List<string> MonitorLines(IReadOnlyList<string> nicks) =>
        [.. Chunks(nicks).Select(c => $"MONITOR + {string.Join(',', c)}")];

    private List<string> IsonLines(IReadOnlyList<string> nicks)
    {
        var lines = new List<string>();
        foreach (var c in Chunks(nicks))
        {
            _pending.Enqueue(c);
            lines.Add($"ISON {string.Join(' ', c)}");
        }
        return lines;
    }
}
