using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SexyIRC.App.Model;

namespace SexyIRC.App.Views;

/// <summary>
/// The /list overlay: the channels of one network as they stream in, filtered by name or topic and sorted by users or
/// name. Rebuilds are coalesced (one pending at a time, at most every <see cref="LoadingInterval"/> while the list
/// is loading) and the rows are virtualised, so 50k channels stay responsive. The window sends it ↑↓/Enter/Esc
/// (<see cref="HandleKey"/>) wherever the focus is.
/// </summary>
public partial class ChannelListPanel : UserControl
{
    // While the list streams in, a rebuild (filter + sort of everything) runs at most this often.
    private static readonly TimeSpan LoadingInterval = TimeSpan.FromMilliseconds(100);

    private NetworkSession? _session;
    private ChannelListing? _listing;
    private ChannelSort _sort = ChannelSort.Users;
    private IReadOnlyList<ChannelListEntry> _shown = [];
    private readonly Stopwatch _sinceRefresh = Stopwatch.StartNew();
    private bool _refreshPosted, _opening;
    // The next rebuild brings the selected row into view: opening, a new filter or sort. A redraw while the list
    // loads leaves the scroll where the user put it.
    private bool _scrollToSelection;
    private IDisposable? _refreshTimer;

    public ChannelListPanel()
    {
        InitializeComponent();
        FilterBox.TextChanged += (_, _) =>
        {
            _scrollToSelection = true;
            QueueRefresh(throttle: false);
        };
        UsersTab.Click += (_, _) => Sort = ChannelSort.Users;
        NameTab.Click += (_, _) => Sort = ChannelSort.Name;
        Rows.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Visual v || v.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null) return;
            e.Handled = true;
            HandleKey(Key.Enter);
        };
    }

    /// <summary>Raised by Enter (or a double click) with the chosen channel; the panel closes.</summary>
    public event EventHandler<(NetworkSession Session, string Channel)>? JoinRequested;

    /// <summary>Raised when the panel closes.</summary>
    public event EventHandler? Dismissed;

    public bool IsOpen => IsVisible;

    public ChannelSort Sort
    {
        get => _sort;
        set
        {
            _sort = value;
            UsersTab.Classes.Set("on", value == ChannelSort.Users);
            NameTab.Classes.Set("on", value == ChannelSort.Name);
            _scrollToSelection = true;
            QueueRefresh(throttle: false);
        }
    }

    public string Filter
    {
        get => FilterBox.Text ?? "";
        set => FilterBox.Text = value;
    }

    /// <summary>What the list shows now.</summary>
    public IReadOnlyList<ChannelListEntry> Shown => _shown;

    public int SelectedIndex => Rows.SelectedIndex;

    /// <summary>How many times the list was rebuilt (tests).</summary>
    public int RefreshCount { get; private set; }

    /// <summary>Shows <paramref name="listing"/> of <paramref name="session"/>: its filter, sorted by users, focus in the filter.</summary>
    public void Open(NetworkSession session, ChannelListing listing)
    {
        Detach();
        _session = session;
        _listing = listing;
        listing.Changed += OnListingChanged;
        _sort = ChannelSort.Users;
        UsersTab.Classes.Set("on", true);
        NameTab.Classes.Set("on", false);
        _opening = true;                               // the filter text set here is part of this first rebuild
        FilterBox.Text = listing.InitialFilter;
        FilterBox.CaretIndex = FilterBox.Text.Length;
        _opening = false;
        IsVisible = true;
        _scrollToSelection = true;
        Refresh();
        FilterBox.Focus();
        // The first Focus can be lost while the overlay is being laid out.
        Dispatcher.UIThread.Post(() => FilterBox.Focus(), DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsVisible) return;
        Detach();
        IsVisible = false;
        _shown = [];
        Rows.ItemsSource = null;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>↑↓ move the selection, Enter joins the selected channel (or the first) and closes, Esc closes.</summary>
    internal void HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Up:
                Move(-1);
                break;
            case Key.Down:
                Move(+1);
                break;
            case Key.Enter:
                var session = _session;
                var entry = Rows.SelectedIndex >= 0 && Rows.SelectedIndex < _shown.Count ? _shown[Rows.SelectedIndex]
                    : _shown.Count > 0 ? _shown[0] : null;
                Close();
                if (session is not null && entry is not null) JoinRequested?.Invoke(this, (session, entry.Name));
                break;
            case Key.Escape:
                Close();
                break;
        }
    }

    private void Move(int delta)
    {
        if (_shown.Count == 0) return;
        int index = Math.Clamp(Rows.SelectedIndex + delta, 0, _shown.Count - 1);
        Rows.SelectedIndex = index;
        Rows.ScrollIntoView(index);
    }

    private void Detach()
    {
        if (_listing is not null) _listing.Changed -= OnListingChanged;
        _listing = null;
        _session = null;
        _refreshTimer?.Dispose();
        _refreshTimer = null;
        _refreshPosted = false;
    }

    // The end of the list shows at once; batches while it loads wait for LoadingInterval since the last rebuild.
    private void OnListingChanged(object? sender, EventArgs e) => QueueRefresh(throttle: _listing?.Loading == true);

    private void QueueRefresh(bool throttle)
    {
        if (!IsVisible || _opening || _refreshPosted) return;
        var wait = LoadingInterval - _sinceRefresh.Elapsed;
        if (throttle && wait > TimeSpan.Zero)
        {
            _refreshTimer ??= DispatcherTimer.RunOnce(Refresh, wait, DispatcherPriority.Background);
            return;
        }
        _refreshTimer?.Dispose();
        _refreshTimer = null;
        _refreshPosted = true;
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        _refreshPosted = false;
        _refreshTimer?.Dispose();
        _refreshTimer = null;
        if (!IsVisible || _listing is not { } listing) return;
        string? selected = Rows.SelectedIndex >= 0 && Rows.SelectedIndex < _shown.Count ? _shown[Rows.SelectedIndex].Name : null;
        bool scroll = _scrollToSelection || _shown.Count == 0;   // explicit change or first fill
        _scrollToSelection = false;
        _shown = listing.View(Filter.Trim(), _sort);
        Rows.ItemsSource = _shown;
        int keep = -1;
        if (selected is not null)
        {
            for (int i = 0; i < _shown.Count; i++)
            {
                if (_shown[i].Name != selected) continue;
                keep = i;
                break;
            }
        }
        Rows.SelectedIndex = keep >= 0 ? keep : _shown.Count > 0 ? 0 : -1;
        if (scroll && Rows.SelectedIndex >= 0) Rows.ScrollIntoView(Rows.SelectedIndex);
        HeaderText.Text = $"canales en {listing.Network} · "
                          + (listing.Count == 0 && !listing.Loading ? "sin canales" : $"{listing.Count} canales")
                          + (listing.Loading ? " · cargando…" : "");
        RefreshCount++;
        _sinceRefresh.Restart();
    }
}
