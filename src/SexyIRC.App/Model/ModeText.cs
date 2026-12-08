using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>The event-line texts for mode changes (the "--" is drawn by the nick column, not part of the text).</summary>
public static class ModeText
{
    /// <summary>
    /// One line per op/voice/halfop change and per other mode with an argument ("alice pone +b *!*@x"), in order,
    /// then a single "alice pone modo +nt" line for the modes without argument.
    /// </summary>
    public static IReadOnlyList<string> Channel(string setter, IReadOnlyList<ModeChange> changes)
    {
        var lines = new List<string>();
        var flags = new List<ModeChange>();
        foreach (var c in changes)
        {
            if (c.Argument is null) { flags.Add(c); continue; }
            string? person = c.Mode switch
            {
                'o' => c.Adding ? "da op a" : "quita op a",
                'v' => c.Adding ? "da voz a" : "quita voz a",
                'h' => c.Adding ? "da medio op a" : "quita medio op a",
                _ => null,
            };
            lines.Add(person is null
                ? $"{setter} pone {(c.Adding ? '+' : '-')}{c.Mode} {c.Argument}"
                : $"{setter} {person} {c.Argument}");
        }
        if (flags.Count > 0) lines.Add($"{setter} pone modo {Letters(flags)}");
        return lines;
    }

    /// <summary>"nova pone modo +i".</summary>
    public static string User(string setter, IReadOnlyList<ModeChange> changes) => $"{setter} pone modo {Letters(changes)}";

    /// <summary>The modes of a 324 reply as header text ("+lnt 50"): letters in ordinal order, only <c>l</c> with its value. Mirrors <c>IrcChannel.DisplayModes</c>, which is the rule.</summary>
    public static string Current(IReadOnlyList<ModeChange> changes)
    {
        var added = changes.Where(c => c.Adding).ToList();
        if (added.Count == 0) return "";
        string letters = "+" + string.Concat(added.Select(c => c.Mode).Distinct().OrderBy(m => m));
        return added.FirstOrDefault(c => c.Mode == 'l').Argument is { } limit ? $"{letters} {limit}" : letters;
    }

    // "+nt", or "+n-s" when the signs are mixed: the sign is written again only when it changes.
    private static string Letters(IEnumerable<ModeChange> changes)
    {
        var sb = new System.Text.StringBuilder();
        bool? sign = null;
        foreach (var c in changes)
        {
            if (sign != c.Adding) { sb.Append(c.Adding ? '+' : '-'); sign = c.Adding; }
            sb.Append(c.Mode);
        }
        return sb.ToString();
    }
}
