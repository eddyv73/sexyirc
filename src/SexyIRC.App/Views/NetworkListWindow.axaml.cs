using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Views;

/// <summary>What the network list asks the main window to do; the dialogs it opens belong to <c>owner</c>.</summary>
public sealed record NetworkListActions(
    Func<Window, Task> Add,
    Func<Window, NetworkSession, Task> Edit,
    Func<Window, NetworkSession, Task> Remove,
    Func<NetworkSession, Task> Connect,
    Func<NetworkSession, Task> Disconnect);

/// <summary>
/// The network list, terminal-styled: every network with its state and server, [agregar] [editar] [eliminar]
/// [conectar] [desconectar], the selected network's "conectar al iniciar" and "mostrar esta lista al abrir SexyIRC".
/// Double click connects. Follows the networks live while open.
/// </summary>
public partial class NetworkListWindow : Window
{
    private readonly SessionManager _sessions;
    private readonly NetworkConfig _config;
    private readonly Action<NetworkConfig> _save;
    private readonly NetworkListActions _actions;
    private readonly List<NetworkSession> _shown = [];
    private readonly HashSet<NetworkSession> _watched = new(ReferenceEqualityComparer.Instance);
    private bool _refreshQueued;
    private bool _filling;

    /// <summary>For the XAML loader and previewer only.</summary>
    public NetworkListWindow() : this(
        new SessionManager(new NetworkConfig(), _ => throw new NotSupportedException(), a => a(), save: _ => { }),
        new NetworkConfig(), _ => { },
        new NetworkListActions(_ => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask, _ => Task.CompletedTask)) { }

    public NetworkListWindow(SessionManager sessions, NetworkConfig config, Action<NetworkConfig> save, NetworkListActions actions)
    {
        InitializeComponent();
        _sessions = sessions;
        _config = config;
        _save = save;
        _actions = actions;

        AddButton.Click += (_, _) => Run(() => _actions.Add(this));
        EditButton.Click += (_, _) => { if (Selected is { } s) Run(() => _actions.Edit(this, s)); };
        RemoveButton.Click += (_, _) => { if (Selected is { } s) Run(() => _actions.Remove(this, s)); };
        ConnectButton.Click += (_, _) => { if (Selected is { } s) Run(() => _actions.Connect(s)); };
        DisconnectButton.Click += (_, _) => { if (Selected is { } s) Run(() => _actions.Disconnect(s)); };
        CloseButton.Click += (_, _) => Close();
        List.SelectionChanged += (_, _) => UpdateButtons();
        List.DoubleTapped += (_, _) =>
        {
            if (Selected is { State: SessionState.Disconnected or SessionState.Failed } s) Run(() => _actions.Connect(s));
        };

        AutoConnectCheck.IsCheckedChanged += (_, _) =>
        {
            if (_filling || Selected is not { } s) return;
            s.Entry.AutoConnect = AutoConnectCheck.IsChecked == true;
            if (s.IsSaved) _save(_config);
        };
        ShowOnStartCheck.IsChecked = config.ShowNetworkListOnStart;
        ShowOnStartCheck.IsCheckedChanged += (_, _) =>
        {
            _config.ShowNetworkListOnStart = ShowOnStartCheck.IsChecked == true;
            _save(_config);
        };

        sessions.Sessions.CollectionChanged += OnSessionsChanged;
        Closed += (_, _) =>
        {
            sessions.Sessions.CollectionChanged -= OnSessionsChanged;
            foreach (var s in _watched) s.PropertyChanged -= OnSessionChanged;
            _watched.Clear();
        };
        // Tunnel: Esc closes the list wherever the focus is (the list box would take it otherwise).
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        Refresh();
        if (_shown.Count > 0)
            List.SelectedIndex = Math.Max(0, _shown.FindIndex(s => s.ServerBuffer == sessions.Active || s.Buffers.Contains(sessions.Active!)));
        UpdateButtons();
    }

    private NetworkSession? Selected => List.SelectedIndex is var i and >= 0 && i < _shown.Count ? _shown[i] : null;

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRefresh();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e) => QueueRefresh();

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    /// <summary>Rebuilds the rows, keeping the selected network selected while it exists.</summary>
    private void Refresh()
    {
        var keep = Selected;
        _shown.Clear();
        _shown.AddRange(_sessions.Sessions);
        foreach (var s in _shown)
            if (_watched.Add(s)) s.PropertyChanged += OnSessionChanged;
        foreach (var gone in _watched.Where(s => !_shown.Contains(s)).ToList())
        {
            gone.PropertyChanged -= OnSessionChanged;
            _watched.Remove(gone);
        }

        List.ItemsSource = _shown.Select(Row).ToList();
        EmptyText.IsVisible = _shown.Count == 0;
        int index = keep is null ? -1 : _shown.IndexOf(keep);
        List.SelectedIndex = index >= 0 ? index : _shown.Count > 0 ? 0 : -1;
        UpdateButtons();
    }

    private static Control Row(NetworkSession s)
    {
        bool up = s.State == SessionState.Connected;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,140,8,*") };
        var dot = new TextBlock { Text = up ? "●" : "○", VerticalAlignment = VerticalAlignment.Center }
            .Fg(up ? "AccentBrush" : "MutedBrush");
        var name = new TextBlock
        {
            Text = s.Entry.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = up ? FontWeight.SemiBold : FontWeight.Normal,
        }.Fg("TextStrongBrush");
        var where = new TextBlock
        {
            Text = UiText.NetworkListServer(s.Entry) + (s.IsSaved ? "" : " · sin guardar"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }.Fg("MutedBrush");
        ToolTip.SetTip(grid, s.StateDetail);
        Grid.SetColumn(name, 2);
        Grid.SetColumn(where, 4);
        grid.Children.Add(dot);
        grid.Children.Add(name);
        grid.Children.Add(where);
        return grid;
    }

    private void UpdateButtons()
    {
        var s = Selected;
        EditButton.IsEnabled = RemoveButton.IsEnabled = s is not null;
        ConnectButton.IsEnabled = s is { State: SessionState.Disconnected or SessionState.Failed };
        DisconnectButton.IsEnabled = s is { OffersDisconnect: true };
        _filling = true;
        AutoConnectCheck.IsEnabled = s is not null;
        AutoConnectCheck.IsChecked = s?.Entry.AutoConnect == true;
        _filling = false;
    }

    private static void Run(Func<Task> action) => _ = RunAsync(action);

    private static async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { CrashLog.Write("Lista de redes", ex); }
    }
}
