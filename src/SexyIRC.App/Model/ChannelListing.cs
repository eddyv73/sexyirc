using System.Text.RegularExpressions;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

public sealed record ChannelListEntry(string Name, int Users, string Topic);

public enum ChannelSort { Users, Name }

/// <summary>
/// The channel list of one network as /list streams it. Appending is O(1) and <see cref="Changed"/> fires once per
/// append call, so the panel coalesces and asks for <see cref="View"/> only when it redraws. UI thread only.
/// </summary>
public sealed partial class ChannelListing
{
    private readonly List<ChannelListEntry> _entries = [];

    public ChannelListing(string network, string initialFilter)
    {
        Network = network;
        InitialFilter = initialFilter;
    }

    public string Network { get; }
    public string InitialFilter { get; }
    /// <summary>True until the end of the list (323) or until the connection drops.</summary>
    public bool Loading { get; private set; } = true;
    public int Count => _entries.Count;

    /// <summary>Raised for every <see cref="Add"/> (or batch) and when the list completes.</summary>
    public event EventHandler? Changed;

    internal void Add(ChannelListEntry entry) => AddRange([entry]);

    internal void AddRange(IReadOnlyList<ChannelListEntry> entries)
    {
        if (!Loading || entries.Count == 0) return;
        _entries.AddRange(entries);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Complete()
    {
        if (!Loading) return;
        Loading = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Filters by name or topic (ignoring case); Users: most users first, then name; Name: by name.</summary>
    public IReadOnlyList<ChannelListEntry> View(string filter, ChannelSort sort)
    {
        var result = filter.Length == 0
            ? new List<ChannelListEntry>(_entries)
            : _entries.FindAll(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                    || e.Topic.Contains(filter, StringComparison.OrdinalIgnoreCase));
        result.Sort(sort == ChannelSort.Users
            ? (a, b) => b.Users != a.Users ? b.Users.CompareTo(a.Users) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
            : (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>The topic without mIRC codes and without the "[+modes] " prefix some servers add.</summary>
    public static string CleanTopic(string topic) => ModePrefix().Replace(IrcFormatting.StripCodes(topic), "").Trim();

    [GeneratedRegex(@"^\[\+[^\]]*\](?: |$)")]
    private static partial Regex ModePrefix();
}
