using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>
/// The active network in accent, its numbered buffers ("1:#lobby*", "2:#dev+2"), the connection, lag, transport and
/// the clock (HH:mm, updated every minute).
/// </summary>
public partial class StatusBar : UserControl
{
    private readonly DispatcherTimer _clock = new();
    private readonly List<Action> _unsubscribe = [];
    private SessionManager? _sessions;
    private NetworkConfig? _config;
    private NetworkSession? _session;
    private bool _refreshQueued;
    private IDisposable? _dotBrush;

    public StatusBar()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => TickClock();
        TickClock();
    }

    public void Attach(SessionManager sessions, NetworkConfig config)
    {
        _sessions = sessions;
        _config = config;
        sessions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.Active)) Refresh();
        };
        Refresh();
    }

    private void TickClock()
    {
        var now = DateTimeOffset.Now;
        ClockText.Text = UiText.Clock(now);
        // Next tick just after the minute changes.
        _clock.Stop();
        _clock.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(50);
        _clock.Start();
    }

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        _refreshQueued = false;
        foreach (var undo in _unsubscribe) undo();
        _unsubscribe.Clear();
        Tabs.Children.Clear();

        var active = _sessions?.Active;
        _session = active is null ? null : _sessions!.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, active) || s.Buffers.Contains(active));
        if (_session is not { } s)
        {
            NetworkText.Text = "sexyirc";
            ConnectionText.Text = "";
            LagText.Text = UiText.Lag(null, "");
            TransportText.Text = "";
            SetAway(false);
            SetDot("DecorBrush");
            return;
        }

        Watch(s);
        WatchList(s.Buffers);
        NetworkText.Text = s.Entry.Name;
        ConnectionText.Text = UiText.Connection(s.Via, _config?.LocalBouncer.Port ?? 6698);
        SetDot(s.State == SessionState.Connected ? "AccentBrush" : "DecorBrush");
        LagText.Text = UiText.Lag(s.Lag, s.Via);
        SetAway(s.IsAway);
        TransportText.Text = UiText.Transport(s.Entry.ViaBouncer || s.Via.StartsWith("bnc", StringComparison.Ordinal), s.Entry.UseTls);

        for (int i = 0; i < s.Buffers.Count; i++)
        {
            var b = s.Buffers[i];
            Watch(b);
            Tabs.Children.Add(Tab(i + 1, b, ReferenceEquals(b, active)));
        }
    }

    private void SetAway(bool away)
    {
        AwayText.Text = UiText.Away(away);
        AwaySeg.IsVisible = away;
    }

    private void SetDot(string brushKey)
    {
        _dotBrush?.Dispose();
        _dotBrush = Res.Bind(ConnectionDot, Border.BackgroundProperty, brushKey);
    }

    private TextBlock Tab(int number, Buffer b, bool active)
    {
        var (label, suffix) = UiText.BufferTab(number, b, active);
        var tb = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        if (active)
        {
            tb.Text = label + suffix;
            tb.FontWeight = FontWeight.SemiBold;
            tb.Fg("TextStrongBrush");
            return tb;
        }
        tb.Fg("RowTextBrush");
        tb.Inlines!.Add(new Run(label));
        if (suffix.Length > 0) tb.Inlines.Add(new Run(suffix).Fg(tb, "AccentBrush"));
        return tb;
    }

    private void Watch(INotifyPropertyChanged source)
    {
        PropertyChangedEventHandler h = (_, e) =>
        {
            if (e.PropertyName is nameof(Buffer.Unread) or nameof(Buffer.Name) or nameof(NetworkSession.State)
                or nameof(NetworkSession.Lag) or nameof(NetworkSession.IsAway) or nameof(NetworkSession.Entry) or nameof(NetworkSession.Via))
                QueueRefresh();
        };
        source.PropertyChanged += h;
        _unsubscribe.Add(() => source.PropertyChanged -= h);
    }

    private void WatchList(INotifyCollectionChanged source)
    {
        NotifyCollectionChangedEventHandler h = (_, _) => QueueRefresh();
        source.CollectionChanged += h;
        _unsubscribe.Add(() => source.CollectionChanged -= h);
    }
}
