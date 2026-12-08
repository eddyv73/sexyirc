using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SexyIRC.App.Model;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>One row of the ban list: the entry as text, plus whether we may remove it.</summary>
public sealed record BanRow(BanEntry Entry, bool CanRemove)
{
    public string ModeLabel => BanListing.ModeLabel(Entry.Mode);
    public string Mask => Entry.Mask;
    public string SetBy => Entry.SetBy ?? "";
    public string When => Entry.SetAt is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
}

/// <summary>
/// The /banlist overlay: the bans (and excepts and invites) of one channel as they load, each with [quitar] while we
/// are op there. Rebuilds are coalesced on the listing's Changed and on the channel's user list (our op status).
/// The window sends it ↑↓/Enter/Esc (<see cref="HandleKey"/>) wherever the focus is.
/// </summary>
public partial class BanListPanel : UserControl
{
    private NetworkSession? _session;
    private Buffer? _channel;
    private BanListing? _listing;
    private bool _refreshPosted;

    public BanListPanel()
    {
        InitializeComponent();
    }

    /// <summary>Raised when the panel closes.</summary>
    public event EventHandler? Dismissed;

    public bool IsOpen => IsVisible;

    /// <summary>The [quitar] buttons showing now (tests).</summary>
    public IReadOnlyList<Button> RemoveButtons =>
        [.. Rows.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    public void Open(NetworkSession session, Buffer channel, BanListing listing)
    {
        Detach();
        _session = session;
        _channel = channel;
        _listing = listing;
        listing.Changed += OnChanged;
        session.UsersChanged += OnUsersChanged;
        IsVisible = true;
        Refresh();
    }

    public void Close()
    {
        if (!IsVisible) return;
        Detach();
        IsVisible = false;
        Rows.ItemsSource = null;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>↑↓ move the selection, Esc closes; Enter does nothing (removing is a click on [quitar]).</summary>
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
            case Key.Escape:
                Close();
                break;
        }
    }

    private void Move(int delta)
    {
        int count = (Rows.ItemsSource as IReadOnlyList<BanRow>)?.Count ?? 0;
        if (count == 0) return;
        int index = Math.Clamp(Rows.SelectedIndex + delta, 0, count - 1);
        Rows.SelectedIndex = index;
        Rows.ScrollIntoView(index);
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: BanRow row } || _session is not { } session || _channel is not { } channel) return;
        if (!session.IsOpIn(channel)) return;          // ops can be lost while the panel stays open: check again at click time
        session.RemoveListMode(channel, row.Entry.Mode, row.Entry.Mask);   // the row goes when the MODE comes back
    }

    private void Detach()
    {
        if (_listing is not null) _listing.Changed -= OnChanged;
        if (_session is not null) _session.UsersChanged -= OnUsersChanged;
        _listing = null;
        _session = null;
        _channel = null;
        _refreshPosted = false;
    }

    private void OnChanged(object? sender, EventArgs e) => QueueRefresh();

    private void OnUsersChanged(object? sender, Buffer b)
    {
        if (ReferenceEquals(b, _channel)) QueueRefresh();
    }

    private void QueueRefresh()
    {
        if (!IsVisible || _refreshPosted) return;
        _refreshPosted = true;
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        _refreshPosted = false;
        if (!IsVisible || _listing is not { } listing || _session is not { } session || _channel is not { } channel) return;
        bool op = session.IsOpIn(channel);
        var previous = Rows.SelectedIndex >= 0 && Rows.ItemsSource is IReadOnlyList<BanRow> old && Rows.SelectedIndex < old.Count
            ? old[Rows.SelectedIndex].Entry : null;
        var rows = listing.Entries.Select(e => new BanRow(e, op)).ToList();
        Rows.ItemsSource = rows;
        int keep = previous is null ? -1 : rows.FindIndex(r => r.Entry == previous);
        Rows.SelectedIndex = keep >= 0 ? keep : -1;
        EmptyText.IsVisible = rows.Count == 0 && !listing.Loading;
        HeaderText.Text = $"bans de {listing.Channel}" + (listing.Loading ? " · cargando…" : "");
    }
}
