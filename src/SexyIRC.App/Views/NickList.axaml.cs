using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>Members of the active channel: "nicks [N]", operators and voiced first, the user's own nick marked "tú".</summary>
public partial class NickList : UserControl
{
    private SessionManager? _sessions;
    private NetworkSession? _session;
    private ScrollViewer? _scroll;
    private bool _refreshQueued;

    public NickList()
    {
        InitializeComponent();
        NicksList.TemplateApplied += (_, e) => _scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
    }

    /// <summary>How many times the list was rebuilt (membership bursts are coalesced into one).</summary>
    internal int RefreshCount { get; private set; }

    /// <summary>A nick was double-clicked (to open a query with it).</summary>
    public event EventHandler<string>? NickActivated;

    /// <summary>The nick menu opened last (for the checks).</summary>
    internal ContextMenu? LastMenu { get; private set; }

    /// <summary>A nick menu item asks to run a command (e.g. "/whois bob") in the active channel.</summary>
    public event EventHandler<string>? CommandRequested;

    /// <summary>The active buffer is a channel (the only kind with members).</summary>
    public bool HasMembers => _sessions?.Active?.Kind == BufferKind.Channel;

    public event EventHandler? HasMembersChanged;

    public void Attach(SessionManager sessions)
    {
        _sessions = sessions;
        sessions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.Active)) Follow();
        };
        NicksList.DoubleTapped += (_, _) =>
        {
            if (NicksList.SelectedItem is NickRow row) NickActivated?.Invoke(this, row.Nick);
        };
        NicksList.ContextRequested += OnContextRequested;
        Follow();
    }

    /// <summary>Right click on a nick: selects it and opens its menu (<see cref="NickMenu"/>).</summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: NickRow row } item) return;
        e.Handled = true;
        NicksList.SelectedItem = row;
        bool iAmOp = NicksList.ItemsSource is IEnumerable<NickRow> rows && rows.Any(r => r.IsSelf && r.IsOp);
        var menu = new ContextMenu { ItemsSource = NickMenu.For(row, iAmOp).Select(x => ToItem(x, row.Nick)).ToList() };
        LastMenu = menu;
        menu.Open(item);
    }

    private Control ToItem(NickMenuEntry entry, string nick)
    {
        if (entry.Header is null) return new Separator();
        var item = new MenuItem { Header = entry.Header, IsEnabled = entry.IsEnabled };
        if (entry.Children is { } children)
            item.ItemsSource = children.Select(c => ToItem(c, nick)).ToList();
        else
            item.Click += (_, _) =>
            {
                if (entry.OpenQuery) NickActivated?.Invoke(this, nick);
                else if (entry.CopyNick) _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(nick);
                else if (entry.Command is { } command) CommandRequested?.Invoke(this, command);
            };
        return item;
    }

    private void Follow()
    {
        if (_session is not null)
        {
            _session.UsersChanged -= OnUsersChanged;
            _session.PropertyChanged -= OnSessionChanged;
        }
        _session = _sessions?.Active is { } b ? _sessions.Sessions.FirstOrDefault(s => Owns(s, b)) : null;
        if (_session is not null)
        {
            _session.UsersChanged += OnUsersChanged;
            _session.PropertyChanged += OnSessionChanged;
        }
        Refresh(keepPosition: false);
        HasMembersChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool Owns(NetworkSession s, Buffer b) => ReferenceEquals(s.ServerBuffer, b) || s.Buffers.Contains(b);

    private void OnUsersChanged(object? sender, Buffer b)
    {
        if (ReferenceEquals(b, _sessions?.Active)) QueueRefresh();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NetworkSession.Nick)) QueueRefresh();
    }

    // A netsplit brings hundreds of membership changes: one rebuild per dispatcher pass.
    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() => Refresh(keepPosition: true), DispatcherPriority.Background);
    }

    private void Refresh(bool keepPosition)
    {
        _refreshQueued = false;
        RefreshCount++;
        string? selected = keepPosition ? (NicksList.SelectedItem as NickRow)?.Nick : null;
        Vector offset = keepPosition && _scroll is not null ? _scroll.Offset : default;

        var users = _session is not null && _sessions?.Active is { Kind: BufferKind.Channel } b ? _session.UsersOf(b) : [];
        var rows = NickRows.From(users, _session?.Nick ?? "");
        NicksList.ItemsSource = rows;
        CountText.Text = UiText.NickCount(users.Count);

        if (!keepPosition) return;
        if (selected is not null)
            NicksList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Nick, selected, StringComparison.OrdinalIgnoreCase));
        if (_scroll is not null && offset != default)
            Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Loaded);
    }
}
