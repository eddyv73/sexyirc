using System.Text;

namespace SexyIRC.Core.Irc;

/// <summary>A channel to join, with its key (<c>+k</c>) when it has one.</summary>
public readonly record struct JoinTarget(string Channel, string? Key)
{
    /// <summary>"#canal" or "#canal:clave" (the form used in autojoin lists; ':' cannot appear in a channel name).</summary>
    public override string ToString() => Key is null ? Channel : $"{Channel}:{Key}";
}

/// <summary>Builds JOIN lines for many channels: keyed channels first, so <c>JOIN #a,#b k1,k2</c> lines up.</summary>
public static class IrcJoin
{
    // Room for the prefix the server adds when relaying, well under the 512-byte line limit.
    private const int MaxLineBytes = 400;

    /// <summary>"#canal" or "#canal:clave" (or "#canal clave"); null for an empty entry.</summary>
    public static JoinTarget? Parse(string entry)
    {
        string e = entry.Trim();
        if (e.Length == 0) return null;
        int cut = e.IndexOfAny([':', ' ']);
        if (cut < 0) return new JoinTarget(e, null);
        string channel = e[..cut].Trim();
        string key = e[(cut + 1)..].Trim();
        if (channel.Length == 0) return null;
        return new JoinTarget(channel, key.Length == 0 || key.Contains(' ') || key.Contains(',') ? null : key);
    }

    /// <summary>Parses a list of entries, dropping duplicates (case-insensitive; the first key seen wins).</summary>
    public static IReadOnlyList<JoinTarget> ParseAll(IEnumerable<string> entries) =>
        Merge(entries.Select(Parse).OfType<JoinTarget>());

    /// <summary>Drops duplicate channels (case-insensitive): the first one is kept, taking a key from a later one if it had none.</summary>
    public static IReadOnlyList<JoinTarget> Merge(IEnumerable<JoinTarget> targets)
    {
        var order = new List<string>();
        var byName = new Dictionary<string, JoinTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
        {
            if (!IrcTargets.IsValidTarget(t.Channel)) continue;
            if (byName.TryGetValue(t.Channel, out var seen))
            {
                if (seen.Key is null && t.Key is not null) byName[t.Channel] = seen with { Key = t.Key };
                continue;
            }
            byName[t.Channel] = t;
            order.Add(t.Channel);
        }
        return order.Select(n => byName[n]).ToList();
    }

    /// <summary>
    /// JOIN lines for <paramref name="targets"/>: channels with a key first (their keys in the same order), then the
    /// rest, split so that no line is too long.
    /// </summary>
    public static IReadOnlyList<string> Lines(IEnumerable<JoinTarget> targets)
    {
        var all = Merge(targets);
        var ordered = all.Where(t => t.Key is not null).Concat(all.Where(t => t.Key is null)).ToList();
        var lines = new List<string>();
        var channels = new List<string>();
        var keys = new List<string>();
        int size = 0;
        foreach (var t in ordered)
        {
            int add = Encoding.UTF8.GetByteCount(t.Channel) + 1 + (t.Key is null ? 0 : Encoding.UTF8.GetByteCount(t.Key) + 1);
            if (channels.Count > 0 && size + add > MaxLineBytes) Flush();
            channels.Add(t.Channel);
            if (t.Key is not null) keys.Add(t.Key);
            size += add;
        }
        Flush();
        return lines;

        void Flush()
        {
            if (channels.Count == 0) return;
            lines.Add(keys.Count == 0 ? $"JOIN {string.Join(',', channels)}" : $"JOIN {string.Join(',', channels)} {string.Join(',', keys)}");
            channels.Clear();
            keys.Clear();
            size = 0;
        }
    }
}
