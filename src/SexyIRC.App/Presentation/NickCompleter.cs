using SexyIRC.App.Model;

namespace SexyIRC.App.Presentation;

/// <summary>What Tab can complete in a buffer: nicks (in the order to offer them), channels and /commands (without "/").</summary>
public sealed record CompletionSource(IReadOnlyList<string> Nicks, IReadOnlyList<string> Channels, IReadOnlyList<string> Commands)
{
    public static CompletionSource OfNicks(IReadOnlyList<string> nicks) => new(nicks, [], []);
}

/// <summary>
/// Tab completion in the prompt. The first Tab completes the word before the caret with the first candidate that
/// starts with it; further Tabs cycle through the other matches until the text or caret is changed by something else.
/// A word starting with "/" at the start of the line completes a command ("/join "); one starting with a channel
/// prefix (#, &amp;, +, !) completes a channel ("#dev "); any other word a nick ("nick: " at the start of the line,
/// "nick " elsewhere). The matches are taken when the cycle starts, so new lines arriving meanwhile do not reorder them.
/// </summary>
public sealed class NickCompleter
{
    private string? _prefix;
    private int _wordStart;
    private int _index;
    private List<string> _matches = [];
    private string _suffix = " ";
    private string? _lastText;
    private int _lastCaret;

    /// <summary>The completed text and caret, or null when nothing matches.</summary>
    public (string Text, int Caret)? Complete(string text, int caret, IReadOnlyList<string> nicks) =>
        Complete(text, caret, CompletionSource.OfNicks(nicks));

    /// <summary>The completed text and caret, or null when nothing matches.</summary>
    public (string Text, int Caret)? Complete(string text, int caret, CompletionSource source)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        bool cycling = _prefix is not null && text == _lastText && caret == _lastCaret;
        if (!cycling)
        {
            int start = caret;
            while (start > 0 && text[start - 1] != ' ') start--;
            string word = text[start..caret];
            if (word.Length == 0) return null;
            _prefix = word;
            _wordStart = start;
            _index = -1;
            (_matches, _suffix) = Candidates(word, start == 0, source);
        }

        if (_matches.Count == 0)
        {
            Reset();
            return null;
        }
        _index = (_index + 1) % _matches.Count;

        // When cycling, the previous completion runs from the word start to the caret.
        string before = text[.._wordStart];
        string after = text[caret..];
        string completed = before + _matches[_index] + _suffix;
        _lastText = completed + after;
        _lastCaret = completed.Length;
        return (_lastText, _lastCaret);
    }

    private static (List<string> Matches, string Suffix) Candidates(string word, bool lineStart, CompletionSource source)
    {
        if (lineStart && word.StartsWith('/') && !word.StartsWith("//", StringComparison.Ordinal))
        {
            string verb = word[1..];
            return (source.Commands.Where(c => c.StartsWith(verb, StringComparison.OrdinalIgnoreCase))
                .Select(c => "/" + c).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), " ");
        }
        if (word[0] is '#' or '&' or '+' or '!' && source.Channels.Any(c => c.StartsWith(word[0])))
            return (Matching(source.Channels, word), " ");
        return (Matching(source.Nicks, word), lineStart ? ": " : " ");
    }

    private static List<string> Matching(IReadOnlyList<string> candidates, string prefix) =>
        candidates.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public void Reset()
    {
        _prefix = null;
        _lastText = null;
        _matches = [];
    }

    /// <summary>
    /// The nicks of a channel in the order Tab offers them: whoever spoke most recently in <paramref name="lines"/>
    /// first (messages, actions and notices, newest line first), then the rest in the order of
    /// <paramref name="members"/> (rank, then name, as the nick list). Only current members; our own nick goes last.
    /// </summary>
    public static List<string> OrderNicks(IReadOnlyList<string> members, IReadOnlyList<BufferLine> lines, string myNick)
    {
        var present = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in members) present.TryAdd(m, m);
        var ordered = new List<string>(members.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = lines.Count - 1; i >= 0 && seen.Count < present.Count; i--)
        {
            var l = lines[i];
            if (l.IsSelf || l.Kind is not (LineKind.Message or LineKind.Action or LineKind.Notice)) continue;
            if (present.TryGetValue(l.Nick, out var nick) && seen.Add(nick)) ordered.Add(nick);
        }
        foreach (var m in members)
            if (!string.Equals(m, myNick, StringComparison.OrdinalIgnoreCase) && seen.Add(m)) ordered.Add(m);
        foreach (var m in members)
            if (seen.Add(m)) ordered.Add(m);
        return ordered;
    }
}
