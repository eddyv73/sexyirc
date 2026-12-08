using System.Collections.ObjectModel;

namespace SexyIRC.Core.Irc;

/// <summary>Tracks membership and (optionally) topic for one joined channel.</summary>
public sealed class IrcChannel
{
    public required string Name { get; init; }
    public string? Topic { get; set; }

    private readonly Dictionary<string, IrcUser> _users = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IrcUser> Users => _users.Values;
    public int UserCount => _users.Count;

    public IrcUser AddOrUpdate(string nick, string prefixes)
    {
        if (_users.TryGetValue(nick, out var existing))
        {
            existing.Prefixes = prefixes;
            return existing;
        }
        var user = new IrcUser { Nick = nick, Prefixes = prefixes };
        _users[nick] = user;
        return user;
    }

    /// <summary>Adds or removes one membership prefix, keeping them ordered; false if the nick is not here.</summary>
    public bool SetPrefix(string nick, char prefix, bool adding, IrcIsupport isupport)
    {
        if (!_users.TryGetValue(nick, out var user)) return false;
        string without = user.Prefixes.Replace(prefix.ToString(), "");
        user.Prefixes = isupport.OrderPrefixes(adding ? without + prefix : without);
        return true;
    }

    private readonly SortedDictionary<char, string?> _modes = new();

    /// <summary>Channel modes currently set (types B, C and D); list modes such as bans are not stored.</summary>
    public IReadOnlyDictionary<char, string?> Modes => _modes;
    /// <summary>True once a 324 has told us the channel modes.</summary>
    public bool ModesKnown { get; private set; }

    /// <summary>Applies one mode change; membership prefixes and list (type A) modes are ignored here.</summary>
    public void ApplyMode(ModeChange change, IrcIsupport isupport)
    {
        if (isupport.PrefixModes.Contains(change.Mode) || isupport.ListModes.Contains(change.Mode)) return;
        if (change.Adding) _modes[change.Mode] = change.Argument;
        else _modes.Remove(change.Mode);
    }

    /// <summary>Replaces all stored modes with the ones from a 324 reply.</summary>
    public void ReplaceModes(IReadOnlyList<ModeChange> changes, IrcIsupport isupport)
    {
        _modes.Clear();
        foreach (var change in changes) ApplyMode(change, isupport);
        ModesKnown = true;
    }

    /// <summary>Modes as shown to the user: letters in ordinal order, only <c>l</c> with its value ("+lnt 50"); "" if none.</summary>
    public string DisplayModes
    {
        get
        {
            if (_modes.Count == 0) return "";
            string letters = "+" + string.Concat(_modes.Keys.OrderBy(k => k));
            return _modes.TryGetValue('l', out string? limit) && limit is not null ? $"{letters} {limit}" : letters;
        }
    }

    /// <summary>Parameters to relay a 324: <c>["+klnt", "key", "50"]</c>, or <c>["+"]</c> when there are no modes.</summary>
    public IReadOnlyList<string> ModeParameters()
    {
        var keys = _modes.Keys.OrderBy(k => k).ToList();
        var result = new List<string> { "+" + string.Concat(keys) };
        result.AddRange(keys.Select(k => _modes[k]).OfType<string>());
        return result;
    }

    public bool Remove(string nick) => _users.Remove(nick);

    public bool TryGet(string nick, out IrcUser user) => _users.TryGetValue(nick, out user!);

    public void Rename(string oldNick, string newNick)
    {
        if (_users.Remove(oldNick, out var user))
        {
            user.Nick = newNick;
            _users[newNick] = user;
        }
    }

    public void Clear() => _users.Clear();
}
