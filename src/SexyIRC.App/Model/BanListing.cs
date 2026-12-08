namespace SexyIRC.App.Model;

public sealed record BanEntry(char Mode, string Mask, string? SetBy, DateTimeOffset? SetAt);

/// <summary>
/// The ban list of one channel (plus excepts and invites when the server has them), in arrival order. It stays
/// live after loading: MODE changes add and remove entries. UI thread only.
/// </summary>
public sealed class BanListing
{
    private readonly List<BanEntry> _entries = [];
    private readonly HashSet<char> _pending;

    public BanListing(string channel, string modes)
    {
        Channel = channel;
        Modes = modes;
        _pending = [.. modes];
    }

    public string Channel { get; }
    public string Modes { get; }
    /// <summary>True until the end of every list asked for (or until the connection drops).</summary>
    public bool Loading => _pending.Count > 0;
    public IReadOnlyList<BanEntry> Entries => _entries;

    public event EventHandler? Changed;

    internal bool IsPending(char mode) => _pending.Contains(mode);

    internal void Add(BanEntry e)
    {
        if (_entries.Exists(x => x.Mode == e.Mode && string.Equals(x.Mask, e.Mask, StringComparison.OrdinalIgnoreCase))) return;
        _entries.Add(e);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void End(char mode)
    {
        if (_pending.Remove(mode)) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ends every list still pending (the server refused, or the connection went away).</summary>
    internal void EndAll()
    {
        if (_pending.Count == 0) return;
        _pending.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Remove(char mode, string mask)
    {
        if (_entries.RemoveAll(x => x.Mode == mode && string.Equals(x.Mask, mask, StringComparison.OrdinalIgnoreCase)) > 0)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public static string ModeLabel(char mode) => mode switch
    {
        'b' => "ban",
        'e' => "excepción",
        'I' => "invitación",
        _ => mode.ToString(),
    };
}
