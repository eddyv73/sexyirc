using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>
/// Networks and their buffers. The network row is its server buffer; clicking a row makes it the active buffer,
/// the arrow folds the network, and the network's context menu connects, edits or removes it.
/// </summary>
public partial class BufferTree : UserControl
{
    private SessionManager? _sessions;
    private readonly HashSet<NetworkSession> _collapsed = new(ReferenceEqualityComparer.Instance);
    // One row per TreeItem.Key, created once and refilled on every update, so an open context menu stays open.
    private readonly Dictionary<object, Border> _rows = [];
    private readonly Dictionary<NetworkSession, MenuItem> _toggles = new(ReferenceEqualityComparer.Instance);
    // One subscription per source (network, its buffer list, buffer), removed when the source goes away.
    private readonly Dictionary<object, Action> _subscriptions = new(ReferenceEqualityComparer.Instance);
    private bool _updateQueued;

    public BufferTree()
    {
        InitializeComponent();
        CheatGo.Text = $"{UiText.Mod("1…9")} ir a buffer";
        CheatNext.Text = $"{UiText.Mod("↑↓")} siguiente";
        PaletteButton.Click += (_, _) => PaletteRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? PaletteRequested;
    public event EventHandler? AddNetworkRequested;
    public event EventHandler<NetworkSession>? ConnectRequested;
    public event EventHandler<NetworkSession>? DisconnectRequested;
    public event EventHandler<NetworkSession>? EditRequested;
    public event EventHandler<NetworkSession>? RemoveRequested;

    /// <summary>Rows created since <see cref="Attach"/> (for the checks: an update that only refills creates none).</summary>
    public int RowsCreated { get; private set; }

    public void Attach(SessionManager sessions)
    {
        _sessions = sessions;
        sessions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.Active)) QueueUpdate();
        };
        sessions.Sessions.CollectionChanged += (_, _) => QueueUpdate();
        RowsCreated = 0;
        Update();
    }

    /// <summary>Folds or unfolds the buffers of <paramref name="s"/>.</summary>
    public void SetCollapsed(NetworkSession s, bool collapsed)
    {
        if (collapsed) _collapsed.Add(s);
        else _collapsed.Remove(s);
        Update();
    }

    private void QueueUpdate()
    {
        if (_updateQueued) return;
        _updateQueued = true;
        Dispatcher.UIThread.Post(Update, DispatcherPriority.Background);
    }

    private void Update()
    {
        _updateQueued = false;
        if (_sessions is not { } sm) return;

        var home = sm.Sessions.FirstOrDefault(s => s.State == SessionState.Connected) ?? sm.Sessions.FirstOrDefault();
        HomeText.Text = UiText.Home(home?.Nick ?? "", home?.IsAway ?? false);
        bool mac = OperatingSystem.IsMacOS();
        Track(sm);

        var want = new List<Control>();
        foreach (var item in TreeLayout.Build(sm, _collapsed, mac))
        {
            if (!_rows.TryGetValue(item.Key, out var row))
            {
                row = Create(item);
                _rows[item.Key] = row;
                RowsCreated++;
            }
            Fill(row, item, mac);
            want.Add(row);
        }
        Arrange(want);
    }

    /// <summary>Puts <paramref name="want"/> in <see cref="Rows"/> with the fewest moves; rows already in place are not touched.</summary>
    private void Arrange(List<Control> want)
    {
        var children = Rows.Children;
        if (children.SequenceEqual(want)) return;
        // Remove first (backwards), so a removed row does not shift every row after it during the moves below.
        var keep = new HashSet<Control>(want);
        for (int i = children.Count - 1; i >= 0; i--)
            if (!keep.Contains((Control)children[i])) children.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], want[i])) continue;
            int at = children.IndexOf(want[i]);
            if (at > i) children.Move(at, i);
            else children.Insert(i, want[i]);
        }
    }

    /// <summary>Subscribes to new networks and buffers, and drops the subscriptions and rows of the ones that are gone.</summary>
    private void Track(SessionManager sm)
    {
        var live = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var s in sm.Sessions)
        {
            live.Add(s);
            live.Add(s.Buffers);
            foreach (var b in s.Buffers) live.Add(b);
        }
        foreach (var source in live)
            if (!_subscriptions.ContainsKey(source))
                _subscriptions[source] = source is INotifyCollectionChanged list ? WatchList(list) : Watch((INotifyPropertyChanged)source);
        foreach (var source in _subscriptions.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _subscriptions[source]();
            _subscriptions.Remove(source);
        }

        bool Alive(object key) => key switch
        {
            NetworkSession or Buffer => live.Contains(key),
            ValueTuple<string, NetworkSession?> { Item2: { } after } => live.Contains(after),
            _ => true,
        };
        foreach (var key in _rows.Keys.Where(k => !Alive(k)).ToList())
        {
            _rows.Remove(key);
            if (key is NetworkSession gone) _toggles.Remove(gone);
        }
    }

    private Border Create(TreeItem item) => item switch
    {
        NetworkItem n => NetworkRow(n.Session),
        BufferItem b => Row(() => _sessions!.Active = b.Buffer),
        AddItem => Row(() => AddNetworkRequested?.Invoke(this, EventArgs.Empty)),
        _ => new Border { Height = 8 },
    };

    private void Fill(Border row, TreeItem item, bool mac)
    {
        switch (item)
        {
            case NetworkItem n:
                row.Child = NetworkContent(n.Session, n.Collapsed, n.IsActive);
                row.Classes.Set("active", n.IsActive);
                ToolTip.SetTip(row, n.Session.StateDetail);
                bool up = n.Session.OffersDisconnect;               // also while it keeps retrying by itself
                var toggle = _toggles[n.Session];
                toggle.Header = up ? "Desconectar" : "Conectar";
                toggle.Tag = up;
                break;
            case BufferItem b:
                row.Child = BufferContent(b.Buffer, b.IsLast, b.ShortcutKey, b.IsActive);
                row.Classes.Set("active", b.IsActive);
                break;
            case AddItem:
                row.Child ??= AddContent(mac);
                break;
        }
    }

    // ---- rows -------------------------------------------------------------

    /// <summary>The network's row and its context menu, created once; <see cref="Fill"/> sets the content and the menu's first item.</summary>
    private Border NetworkRow(NetworkSession s)
    {
        var row = Row(() => _sessions!.Active = s.ServerBuffer);
        row.DoubleTapped += (_, _) =>
        {
            if (s.State is SessionState.Disconnected or SessionState.Failed) ConnectRequested?.Invoke(this, s);
        };
        row.ContextMenu = NetworkMenu(s);
        return row;
    }

    private Control NetworkContent(NetworkSession s, bool collapsed, bool isActive)
    {
        bool connected = s.State == SessionState.Connected;
        string nameBrush = isActive ? "" : connected ? (collapsed ? "TextSoftBrush" : "TextStrongBrush") : "MutedBrush";

        var arrow = Res.Text(collapsed ? "▸ " : "▾ ", "MutedBrush");
        arrow.Cursor = new Cursor(StandardCursorType.Hand);
        arrow.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            SetCollapsed(s, !_collapsed.Contains(s));
        };

        var name = new TextBlock
        {
            Text = s.Entry.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = isActive || (connected && !collapsed) ? FontWeight.SemiBold : FontWeight.Normal,
        };
        if (isActive) name.Foreground = Brushes.White;
        else name.Fg(nameBrush);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (connected)
        {
            var dot = Res.Dot("AccentBrush");
            dot.Margin = new Thickness(0, 0, 6, 0);
            right.Children.Add(dot);
        }
        right.Children.Add(Res.Text(UiText.NetworkNote(s.State, s.Via, collapsed, s.Buffers.Count), "MutedBrush", 11));
        right.Children.Add(MoreButton(s, isActive));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(arrow);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>
    /// The visible way to the network's menu (Conectar/Editar/Eliminar), which is otherwise only a right click away:
    /// a ⋯ that opens the same context menu under itself.
    /// </summary>
    private Control MoreButton(NetworkSession s, bool isActive)
    {
        var more = new TextBlock { Text = "⋯", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        if (isActive) more.Foreground = Brushes.White;
        else more.Fg("MutedBrush");
        more.Margin = new Thickness(8, 0, 2, 0);
        more.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(more, "opciones de la red");
        more.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (_rows.TryGetValue(s, out var row) && row.ContextMenu is { } menu) menu.Open(more);
        };
        return more;
    }

    private ContextMenu NetworkMenu(NetworkSession s)
    {
        var toggle = new MenuItem();
        _toggles[s] = toggle;
        toggle.Click += (_, _) =>
        {
            if (toggle.Tag is true) DisconnectRequested?.Invoke(this, s);
            else ConnectRequested?.Invoke(this, s);
        };
        var edit = new MenuItem { Header = "Editar" };
        edit.Click += (_, _) => EditRequested?.Invoke(this, s);
        var remove = new MenuItem { Header = "Eliminar" };
        remove.Click += (_, _) => RemoveRequested?.Invoke(this, s);
        return new ContextMenu { ItemsSource = new[] { toggle, edit, remove } };
    }

    private static Control BufferContent(Buffer b, bool isLast, string key, bool isActive)
    {
        var (sigil, name) = UiText.TreeName(b);
        bool unread = b.Unread > 0;

        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Inlines!.Add(new Avalonia.Controls.Documents.Run(UiText.Branch(isLast)).Fg(label, "DecorBrush"));
        label.Inlines.Add(new Avalonia.Controls.Documents.Run(sigil).Fg(label, b.Kind == BufferKind.Channel ? "DecorBrush" : "MutedBrush"));
        label.Inlines.Add(new Avalonia.Controls.Documents.Run(name));
        if (isActive)
        {
            label.Foreground = Brushes.White;
            label.FontWeight = FontWeight.SemiBold;
        }
        else if (unread)
        {
            label.Fg("TextStrongBrush");
            label.FontWeight = FontWeight.SemiBold;
        }
        else label.Fg("RowTextBrush");

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (unread && !isActive)
        {
            var badge = new Border
            {
                Padding = new Thickness(5, 0),
                Height = 16,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = b.Unread.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                }.Fg("OnAccentBrush"),
            };
            Res.Bind(badge, Border.BackgroundProperty, "AccentBrush");
            right.Children.Add(badge);
        }
        if (key.Length > 0) right.Children.Add(Res.Text(key, "MutedBrush", 11));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(label);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static Control AddContent(bool mac)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(Res.Text("+ agregar red", "AccentBrush"));
        var key = Res.Text(UiText.Mod("N", mac), "MutedBrush", 11);
        Grid.SetColumn(key, 1);
        grid.Children.Add(key);
        return grid;
    }

    private static Border Row(Action onClick)
    {
        var row = new Border();
        row.Classes.Add("tnode");
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                e.Handled = true;
                onClick();
            }
        };
        return row;
    }

    // ---- change tracking -----------------------------------------------------

    /// <summary>Queues an update when something the tree shows changes; returns the unsubscribe.</summary>
    private Action Watch(INotifyPropertyChanged source)
    {
        PropertyChangedEventHandler h = (_, e) =>
        {
            if (e.PropertyName is nameof(Buffer.Unread) or nameof(Buffer.HasMention) or nameof(Buffer.Name)
                or nameof(NetworkSession.State) or nameof(NetworkSession.StateDetail) or nameof(NetworkSession.Entry)
                or nameof(NetworkSession.Via) or nameof(NetworkSession.Nick) or nameof(NetworkSession.IsAway) or nameof(NetworkSession.OffersDisconnect))
                QueueUpdate();
        };
        source.PropertyChanged += h;
        return () => source.PropertyChanged -= h;
    }

    private Action WatchList(INotifyCollectionChanged source)
    {
        NotifyCollectionChangedEventHandler h = (_, _) => QueueUpdate();
        source.CollectionChanged += h;
        return () => source.CollectionChanged -= h;
    }
}
