namespace SexyIRC.App.Model;

/// <summary>Plays the alert sound; implementations never throw.</summary>
public interface IAlertSound
{
    void Play();
}

/// <summary>
/// Decides when a new line rings the alert: mentions and private messages, never history, log, own lines or the
/// buffer being read, and at most once per <see cref="MinInterval"/> for the whole app. UI-free.
/// </summary>
public sealed class AlertPolicy
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time;
    private DateTimeOffset? _last;

    public AlertPolicy(TimeProvider time) => _time = time;

    /// <summary>True when <paramref name="line"/> should ring; a true also records the time (a rate-limited false does not).</summary>
    public bool ShouldAlert(Buffer b, BufferLine line, bool windowFocused, bool enabled)
    {
        if (!enabled || line.IsHistory || line.FromLog || line.IsSelf) return false;
        if (b.IsOpen && windowFocused) return false;
        bool mention = line.IsMention && line.Kind is LineKind.Message or LineKind.Action or LineKind.Notice;
        bool privateMsg = b.Kind == BufferKind.Query && line.Kind is LineKind.Message or LineKind.Action;
        if (!mention && !privateMsg) return false;
        var now = _time.GetUtcNow();
        if (_last is { } last && now - last < MinInterval) return false;
        _last = now;
        return true;
    }
}
