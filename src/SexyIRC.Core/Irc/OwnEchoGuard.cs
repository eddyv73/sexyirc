namespace SexyIRC.Core.Irc;

/// <summary>
/// Own echoes (PRIVMSG/NOTICE from our nick) that are neither stored nor shared; safe across threads.
/// A message to <c>NickServ,bob</c> may come back as one echo per target, so the echo for each target that is
/// not a service is expected and swallowed once.
/// </summary>
public sealed class OwnEchoGuard(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private readonly List<(string Command, string Target, string Text, DateTimeOffset Expires)> _expected = [];

    public void Expect(string command, string target, string text)
    {
        lock (_lock)
        {
            Prune();
            _expected.Add((command.ToUpperInvariant(), target.ToLowerInvariant(), text, time.GetUtcNow() + Lifetime));
        }
    }

    /// <summary>True once per <see cref="Expect"/>; the target is compared without regard to case.</summary>
    public bool Consume(string command, string target, string text)
    {
        lock (_lock)
        {
            Prune();
            int i = _expected.FindIndex(e => e.Command == command.ToUpperInvariant()
                && e.Target == target.ToLowerInvariant() && e.Text == text);
            if (i < 0) return false;
            _expected.RemoveAt(i);
            return true;
        }
    }

    /// <summary>
    /// If the list mixes services with other targets, expects the echo of each target that is not a service.
    /// True when the list has any service.
    /// </summary>
    public bool ExpectIfServices(string command, string targets, string text)
    {
        var each = IrcTargets.Split(targets);
        if (!each.Any(IrcTargets.IsServices)) return false;
        foreach (string t in each)
            if (!IrcTargets.IsServices(t)) Expect(command, t, text);
        return true;
    }

    private void Prune()
    {
        var now = time.GetUtcNow();
        _expected.RemoveAll(e => e.Expires <= now);
    }
}
