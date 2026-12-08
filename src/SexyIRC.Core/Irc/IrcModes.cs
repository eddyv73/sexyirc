namespace SexyIRC.Core.Irc;

/// <summary>One mode letter being set or unset, with its argument when it takes one.</summary>
public readonly record struct ModeChange(bool Adding, char Mode, string? Argument);

public static class IrcModes
{
    /// <summary>
    /// Parses a channel MODE (<c>["+o-v", "bob", "carol"]</c>). Prefix and type A/B modes always take an argument,
    /// type C only when set, type D never; an unknown letter takes none. A change missing its argument is skipped.
    /// </summary>
    public static IReadOnlyList<ModeChange> ParseChannel(IReadOnlyList<string> modeArgs, IrcIsupport isupport)
    {
        var changes = new List<ModeChange>();
        if (modeArgs.Count == 0) return changes;
        int next = 1;
        bool adding = true;
        foreach (char c in modeArgs[0])
        {
            if (c == '+') { adding = true; continue; }
            if (c == '-') { adding = false; continue; }
            bool takesArg = isupport.PrefixModes.Contains(c) || isupport.ListModes.Contains(c)
                || isupport.ParamModes.Contains(c) || (adding && isupport.SetParamModes.Contains(c));
            if (!takesArg) { changes.Add(new ModeChange(adding, c, null)); continue; }
            if (next >= modeArgs.Count) continue;
            changes.Add(new ModeChange(adding, c, modeArgs[next++]));
        }
        return changes;
    }

    /// <summary>Parses a user MODE string such as <c>+i-w</c>; user modes take no arguments.</summary>
    public static IReadOnlyList<ModeChange> ParseUser(string modes)
    {
        var changes = new List<ModeChange>();
        bool adding = true;
        foreach (char c in modes)
        {
            if (c == '+') adding = true;
            else if (c == '-') adding = false;
            else changes.Add(new ModeChange(adding, c, null));
        }
        return changes;
    }
}
