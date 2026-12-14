namespace SexyIRC.App.Presentation;

/// <summary>
/// What was sent from the prompt in one buffer, newest last, at most <see cref="Capacity"/> entries. ↑ walks to older
/// entries, ↓ back to newer ones; going down past the newest gives back the text that was being written (the draft)
/// before the walk started. Sending, or <see cref="StopWalking"/>, ends the walk.
/// </summary>
public sealed class InputHistory
{
    public const int Capacity = 100;

    private readonly List<string> _entries = [];
    // Index into _entries while walking; _entries.Count = at the draft (not walking).
    private int _index;
    private string _draft = "";

    public IReadOnlyList<string> Entries => _entries;

    /// <summary>True while ↑ moved into the history and ↓ has not come back to the draft.</summary>
    public bool IsWalking => _index < _entries.Count;

    /// <summary>Records a sent line (a repeat of the newest entry is not stored twice) and ends the walk.</summary>
    public void Add(string text)
    {
        if (!string.IsNullOrWhiteSpace(text) && (_entries.Count == 0 || _entries[^1] != text))
        {
            _entries.Add(text);
            if (_entries.Count > Capacity) _entries.RemoveAt(0);
        }
        StopWalking();
    }

    /// <summary>The entry older than the one shown, or null at the oldest (or with no history). <paramref name="current"/> is kept as the draft when the walk starts.</summary>
    public string? Older(string current)
    {
        if (_index == 0) return null;
        if (!IsWalking) _draft = current;
        _index--;
        return _entries[_index];
    }

    /// <summary>The entry newer than the one shown, the draft after the newest, or null when not walking.</summary>
    public string? Newer()
    {
        if (!IsWalking) return null;
        _index++;
        return IsWalking ? _entries[_index] : _draft;
    }

    /// <summary>Leaves the walk where it is: the next ↑ starts again from the newest entry.</summary>
    public void StopWalking()
    {
        _index = _entries.Count;
        _draft = "";
    }
}
