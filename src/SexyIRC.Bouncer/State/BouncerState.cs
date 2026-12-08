using System.Text.Json;

namespace SexyIRC.Bouncer.State;

/// <summary>
/// Persistent bouncer state (<c>state.json</c>): per network + client "last delivered" time, and the
/// channels joined / parted from clients per network. Network, client and channel names compare
/// case-insensitively. Thread-safe; <see cref="Save"/> is atomic (tmp file + move).
/// </summary>
public sealed class BouncerState
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, NetworkState> _networks = new(StringComparer.OrdinalIgnoreCase);

    private BouncerState(string path) => _path = path;

    private sealed class NetworkState
    {
        public Dictionary<string, DateTimeOffset> LastDelivered { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Joined { get; set; } = [];
        public List<string> Parted { get; set; } = [];
    }

    private sealed class FileModel
    {
        public Dictionary<string, NetworkState> Networks { get; set; } = [];
    }

    /// <summary>
    /// Loads <paramref name="path"/>; a missing file yields an empty state. A corrupt or unreadable
    /// file is moved aside to <c>&lt;path&gt;.corrupt</c> and the state starts empty.
    /// </summary>
    public static BouncerState Load(string path)
    {
        var state = new BouncerState(path);
        if (!File.Exists(path)) return state;
        try
        {
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), JsonOptions)
                        ?? throw new JsonException("empty state");
            // JSON nulls (a hand-edited or partly written file) mean "nothing recorded", never a crash.
            foreach (var (name, net) in model.Networks ?? [])
            {
                if (net is null) continue;
                var n = state.Network(name);
                foreach (var (client, time) in net.LastDelivered ?? []) n.LastDelivered[client] = time;
                foreach (var c in net.Joined ?? []) if (!string.IsNullOrEmpty(c)) AddIfMissing(n.Joined, c);
                foreach (var c in net.Parted ?? []) if (!string.IsNullOrEmpty(c)) AddIfMissing(n.Parted, c);
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            state._networks.Clear();
            try { File.Move(path, path + ".corrupt", overwrite: true); }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException) { /* keep running with empty state */ }
        }
        return state;
    }

    public DateTimeOffset? GetLastDelivered(string network, string client)
    {
        lock (_lock)
        {
            return _networks.TryGetValue(network, out var n) && n.LastDelivered.TryGetValue(client, out var t) ? t : null;
        }
    }

    /// <summary>Records <paramref name="time"/>; ignored if not newer than the stored value.</summary>
    public void SetLastDelivered(string network, string client, DateTimeOffset time)
    {
        lock (_lock)
        {
            var n = Network(network);
            if (!n.LastDelivered.TryGetValue(client, out var cur) || time > cur) n.LastDelivered[client] = time;
        }
    }

    /// <summary>Configured channels (config order) then joined ones (join order), minus parted; no duplicates.</summary>
    public IReadOnlyList<string> EffectiveChannels(string network, IEnumerable<string> configured)
    {
        lock (_lock)
        {
            _networks.TryGetValue(network, out var n);
            var result = new List<string>();
            foreach (var c in configured.Concat(n?.Joined ?? []))
            {
                if (n is not null && Contains(n.Parted, c)) continue;
                AddIfMissing(result, c);
            }
            return result;
        }
    }

    public void RecordJoin(string network, string channel)
    {
        lock (_lock)
        {
            var n = Network(network);
            n.Parted.RemoveAll(c => Same(c, channel));
            AddIfMissing(n.Joined, channel);
        }
    }

    public void RecordPart(string network, string channel)
    {
        lock (_lock)
        {
            var n = Network(network);
            n.Joined.RemoveAll(c => Same(c, channel));
            AddIfMissing(n.Parted, channel);
        }
    }

    /// <summary>Writes the state atomically (<c>&lt;path&gt;.tmp</c> then move over the target).</summary>
    public void Save()
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(dir)) SexyIRC.Core.Bouncer.OwnerOnly.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new FileModel { Networks = _networks.ToDictionary(p => p.Key, p => p.Value) }, JsonOptions);

            var tmp = _path + ".tmp";
            File.Delete(tmp); // ensure a fresh file so the 600 mode applies
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(tmp, options))
            using (var w = new StreamWriter(fs))
                w.Write(json);
            File.Move(tmp, _path, overwrite: true);
        }
    }

    private NetworkState Network(string name)
    {
        if (!_networks.TryGetValue(name, out var n)) _networks[name] = n = new NetworkState();
        return n;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Contains(List<string> list, string c) => list.Exists(x => Same(x, c));
    private static void AddIfMissing(List<string> list, string c) { if (!Contains(list, c)) list.Add(c); }
}
