using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// Friend notification (/notify): MONITOR when the server has it, ISON every minute otherwise.
public sealed partial class NetworkSession
{
    public static readonly TimeSpan NotifyInterval = TimeSpan.FromSeconds(60);

    private readonly NotifyTracker _notify = new();
    private ITimer? _notifyTimer;
    // ISUPPORT as last seen on the IRC thread, for a tick that has to start the tracker without a Ready.
    private volatile bool _monitorSeen;
    private volatile int _monitorLimitSeen;

    public IReadOnlyList<string> NotifyNicks => Entry.Notify;

    /// <summary>Notifies about <paramref name="nick"/> (stored lowercase); false if already there. Saves.</summary>
    public bool AddNotify(string nick)
    {
        nick = nick.ToLowerInvariant();
        if (!NotifyTracker.IsValidNick(nick) || Entry.Notify.Contains(nick, StringComparer.OrdinalIgnoreCase)) return false;
        Entry.Notify.Add(nick);
        _save(_config);
        SendNotify(_notify.Added(nick));
        return true;
    }

    /// <summary>Stops notifying about <paramref name="nick"/>; false if it was not there. Saves.</summary>
    public bool RemoveNotify(string nick)
    {
        int i = Entry.Notify.FindIndex(n => string.Equals(n, nick, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        Entry.Notify.RemoveAt(i);
        _save(_config);
        SendNotify(_notify.Removed(nick));
        return true;
    }

    // IRC thread: remembers ISUPPORT and, at Ready (which through a bouncer comes before the JOIN burst), starts on the UI thread.
    private void WireNotify(IrcClient c)
    {
        _monitorSeen = false;
        _monitorLimitSeen = 0;
        c.IsupportChanged += (_, _) => { _monitorSeen = c.Isupport.Monitor; _monitorLimitSeen = c.Isupport.MonitorLimit; };
        c.Ready += (_, _) =>
        {
            bool monitor = c.Isupport.Monitor;
            int limit = c.Isupport.MonitorLimit;
            _monitorSeen = monitor;
            _monitorLimitSeen = limit;
            PostFor(c, () => StartNotify(monitor, limit));
        };
    }

    private void StartNotify(bool monitor, int limit) => SendNotify(_notify.Start(Entry.Notify, monitor, limit));

    private void SendNotify(IReadOnlyList<string> lines)
    {
        if (_client is not { State: ConnectionState.Registered } c) return;
        foreach (var line in lines) c.Send(line);
    }

    private void StartNotifyTimer()
    {
        StopNotifyTimer();
        ITimer? timer = null;
        timer = _time.CreateTimer(_ => _uiPost(() => OnNotifyTick(timer)), null, NotifyInterval, NotifyInterval);
        _notifyTimer = timer;
    }

    private void StopNotifyTimer()
    {
        _notifyTimer?.Dispose();
        _notifyTimer = null;
        _notify.Stop();
    }

    private void OnNotifyTick(ITimer? timer)
    {
        if (timer is null || !ReferenceEquals(timer, _notifyTimer)) return;   // stopped or replaced
        if (_notify.Mode == NotifyMode.Off)
            StartNotify(_monitorSeen, _monitorLimitSeen);
        else
            SendNotify(_notify.Poll(Entry.Notify, refreshMonitor: Entry.ViaBouncer || UsesLocalBouncer));
    }

    private void AddNotifyChanges(IReadOnlyList<NotifyChange> changes)
    {
        foreach (var ch in changes)
            AddLine(ServerBuffer, LineKind.System, "", $"{ch.Nick} {(ch.Online ? "se conectó" : "se desconectó")}");
    }
}
