namespace SexyIRC.App.Model;

/// <summary>Runs queued sends one per <see cref="Interval"/>, the first at once when idle. UI thread only (timers return through <c>uiPost</c>).</summary>
public sealed class PasteQueue
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _time;
    private readonly Action<Action> _uiPost;
    private readonly Queue<(object? Owner, Action Send)> _pending = new();
    private ITimer? _timer;
    private bool _busy;

    public PasteQueue(TimeProvider time, Action<Action> uiPost)
    {
        _time = time;
        _uiPost = uiPost;
    }

    public int Pending => _pending.Count;

    /// <param name="owner">Tags the sends so <see cref="Cancel"/> can drop them (the network they belong to).</param>
    public void Enqueue(IEnumerable<Action> sends, object? owner = null)
    {
        foreach (var s in sends) _pending.Enqueue((owner, s));
        if (!_busy) Step();
    }

    /// <summary>Drops the sends still waiting for <paramref name="owner"/>; the pacing of the others is untouched.</summary>
    public void Cancel(object owner)
    {
        var keep = _pending.Where(p => !ReferenceEquals(p.Owner, owner)).ToList();
        _pending.Clear();
        foreach (var p in keep) _pending.Enqueue(p);
    }

    private void Step()
    {
        _timer?.Dispose();
        _timer = null;
        if (_pending.Count == 0) { _busy = false; return; }
        _busy = true;
        var (_, send) = _pending.Dequeue();
        try { send(); }
        finally { _timer = _time.CreateTimer(_ => _uiPost(Step), null, Interval, Timeout.InfiniteTimeSpan); }
    }
}
