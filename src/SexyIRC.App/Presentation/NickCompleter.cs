namespace SexyIRC.App.Presentation;

/// <summary>
/// Tab completion of nicks in the prompt. The first Tab completes the word before the caret with the first nick that
/// starts with it ("nick: " at the start of the line, "nick " elsewhere); further Tabs cycle through the other matches
/// until the text or caret is changed by something else.
/// </summary>
public sealed class NickCompleter
{
    private string? _prefix;
    private int _wordStart;
    private int _index;
    private string? _lastText;
    private int _lastCaret;

    /// <summary>The completed text and caret, or null when nothing matches.</summary>
    public (string Text, int Caret)? Complete(string text, int caret, IReadOnlyList<string> nicks)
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
        }

        var matches = nicks.Where(n => n.StartsWith(_prefix!, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            Reset();
            return null;
        }
        _index = (_index + 1) % matches.Count;

        // When cycling, the previous completion runs from the word start to the caret.
        string before = text[.._wordStart];
        string after = text[caret..];
        string suffix = _wordStart == 0 ? ": " : " ";
        string completed = before + matches[_index] + suffix;
        _lastText = completed + after;
        _lastCaret = completed.Length;
        return (_lastText, _lastCaret);
    }

    public void Reset()
    {
        _prefix = null;
        _lastText = null;
    }
}
