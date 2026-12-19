using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Threading;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Scripts;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App;

/// <summary>
/// The main window ("Terminal moderna"): network tree, active buffer with its prompt, nick list and status bar, all
/// driven by <see cref="SessionManager"/>. Keyboard shortcuts (<see cref="Shortcuts"/>), the Ctrl+K palette and the
/// accent colour live here.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly TimeSpan QuitOnCloseTimeout = TimeSpan.FromSeconds(3);

    private readonly NetworkConfig _config;
    private readonly Action<NetworkConfig> _save;
    private readonly bool _autoConnect;
    private readonly string? _halloyConfigPath;
    private readonly ILinkLauncher _launcher;
    private bool _showNicks = true;
    // Set when a key press ran a shortcut: any text the same key press would type is dropped.
    private bool _swallowText;

    /// <summary>The app's window: the saved config, real IRC connections, auto-connected networks.</summary>
    public MainWindow() : this(NetworkConfig.Load()) { }

    private MainWindow(NetworkConfig config)
        : this(Build(config), config, autoConnect: true,
            // In the App Sandbox Halloy's folder cannot be read: the palette asks for its config.toml instead.
            halloyConfigPath: AppSandbox.IsActive ? null : HalloyImporter.DefaultConfigPath, launcher: new SystemLinkLauncher(),
            pickHalloyConfig: AppSandbox.IsActive, askTerms: true) { }

    // The real sessions, with the user's scripts already loaded: the public ctor connects when the window opens, and
    // the first connection's events must reach them (a chained ctor cannot run anything before that ctor's body).
    private static SessionManager Build(NetworkConfig config) =>
        LoadScripts(new SessionManager(config, options => new IrcClient(options), RunOnUiThread, log: new ChatLog(ChatLog.DefaultRoot),
            sound: new SystemAlertSound()) { Notifier = new SystemNotifier() }, ScriptHost.DefaultFolder);

    /// <summary>Gives <paramref name="sessions"/> a script host on <paramref name="folder"/> and loads its scripts.</summary>
    internal static SessionManager LoadScripts(SessionManager sessions, string folder)
    {
        sessions.Scripts = new ScriptHost(sessions, folder);
        try { sessions.Scripts.LoadAll(); }
        catch (Exception ex) { CrashLog.Write("Cargar scripts", ex); }
        return sessions;
    }

    /// <param name="sessions">The sessions to show (built on <paramref name="config"/>).</param>
    /// <param name="config">Config of <paramref name="sessions"/>; accent and edits made here are saved with <paramref name="save"/>.</param>
    /// <param name="save">Saves the config (default <see cref="NetworkConfig.Save()"/>).</param>
    /// <param name="autoConnect">Connect the networks marked to connect at start when the window opens.</param>
    /// <param name="halloyConfigPath">
    /// Halloy's config.toml: imported once when the window opens and offered in the palette while it exists. Null: no
    /// Halloy import (the real app passes <see cref="HalloyImporter.DefaultConfigPath"/>).
    /// </param>
    /// <param name="launcher">Opens the URLs clicked in the buffer. Null: nothing is ever opened (the real app passes <see cref="SystemLinkLauncher"/>).</param>
    /// <param name="pickHalloyConfig">
    /// The palette always offers the Halloy import and asks for the config.toml with a file picker (the App Sandbox
    /// build, where <paramref name="halloyConfigPath"/> is null because Halloy's folder is out of reach).
    /// </param>
    /// <param name="askTerms">
    /// Show the moderation notice (<see cref="Views.TermsDialog"/>) when the window opens, until the user accepts it
    /// once (<see cref="NetworkConfig.AcceptedTerms"/>); nothing starts before. The real app passes true.
    /// </param>
    public MainWindow(SessionManager sessions, NetworkConfig config, Action<NetworkConfig>? save = null, bool autoConnect = false,
        string? halloyConfigPath = null, ILinkLauncher? launcher = null, bool pickHalloyConfig = false, bool askTerms = false)
    {
        InitializeComponent();
        Sessions = sessions;
        sessions.WindowFocused = () => IsActive;
        _config = config;
        _save = save ?? (c => c.Save());
        _autoConnect = autoConnect;
        View.ShowFormatting = config.MircColors;
        View.HideJoinParts = config.HideJoinParts;
        _halloyConfigPath = halloyConfigPath;
        _launcher = launcher ?? new NoLinkLauncher();
        SetAccent(config.Accent);

        var commands = new CommandProcessor(sessions)
        {
            ConnectNetwork = ConnectNetworkAsync,
            EnsureSharedNick = () => EnsureNickAsync(null),
        };
        commands.OpenMail = uri => _launcher.Open(uri);
        Tree.Attach(sessions);
        View.Attach(sessions);
        Prompt.Attach(sessions, commands);
        Nicks.Attach(sessions);
        Status.Attach(sessions);

        Tree.ConnectRequested += async (_, s) => await Guard("Conectar", () => ConnectNetworkAsync(s));
        Tree.DisconnectRequested += async (_, s) => await Guard("Desconectar", () => sessions.DisconnectAsync(s));
        Tree.EditRequested += async (_, s) => await Guard("Editar red", () => OpenNetworkDialogAsync(s));
        Tree.RemoveRequested += async (_, s) => await Guard("Eliminar red", () => RemoveNetworkAsync(s));
        Tree.AddNetworkRequested += async (_, _) => await Guard("Agregar red", () => OpenNetworkDialogAsync(null));
        View.NicksToggled += (_, _) => ToggleNicks();
        View.SearchClosed += (_, _) => Prompt.FocusInput();
        View.LinkActivated += (_, a) => OpenLink(a);
        Tree.PaletteRequested += (_, _) => TogglePalette();
        SetUpNativeMenu(commands);
        var actions = new PaletteActions(
            Open: b => sessions.Active = b,
            ToggleConnect: s => _ = PaletteSearch.OffersDisconnect(s)
                ? Guard("Desconectar", () => sessions.DisconnectAsync(s))
                : Guard("Conectar", () => ConnectNetworkAsync(s)),
            AddNetwork: () => _ = Guard("Agregar red", () => OpenNetworkDialogAsync(null)),
            EditNetwork: s => _ = Guard("Editar red", () => OpenNetworkDialogAsync(s)),
            SetAccent: ApplyAccent,
            InsertCommand: Prompt.SetInput);
        Action importHalloy = pickHalloyConfig
            ? () => _ = Guard("Importar redes de Halloy", () => HalloyImporter.ImportPickedAsync(sessions, _config, PickHalloyConfigAsync, _save))
            : () => _ = Guard("Importar redes de Halloy", () =>
            {
                HalloyImporter.ImportCommand(sessions, _config, halloyConfigPath!, _save);
                return Task.CompletedTask;
            });
        // "importar redes de Halloy" is offered while a Halloy config exists.
        Palette.Source = query => PaletteSearch.Search(sessions, query,
            actions with
            {
                OpenNetworkList = OpenNetworkList,
                ImportHalloy = pickHalloyConfig || (halloyConfigPath is not null && File.Exists(halloyConfigPath)) ? importHalloy : null,
                LogOn = _config.Log,
                SoundOn = _config.Sound,
                ToggleSound = ToggleSound,
                MircColorsOn = _config.MircColors,
                ToggleMircColors = ToggleMircColors,
                NotificationsOn = _config.Notifications,
                ToggleNotifications = ToggleNotifications,
                HideJoinPartsOn = _config.HideJoinParts,
                ToggleHideJoinParts = ToggleHideJoinParts,
                ToggleLog = ToggleLog,
                OpenLogFolder = OpenLogFolder,
                Highlights = sessions.Highlights,
                RemoveHighlight = w => { sessions.RemoveHighlight(w); if (sessions.Active is { } b) Say(b, $"ya no resaltas {w}"); },
            });
        Palette.Dismissed += (_, _) => Prompt.FocusInput();
        Prompt.PageRequested += (_, direction) => View.ScrollPage(direction);
        Prompt.BottomRequested += (_, _) => View.ScrollToBottom();
        commands.ChannelListRequested += (_, r) =>
        {
            Palette.Close();
            if (Bans.IsOpen) Bans.Close();
            Channels.Open(r.Session, r.Listing);
        };
        commands.BanListRequested += (_, r) =>
        {
            Palette.Close();
            if (Channels.IsOpen) Channels.Close();
            Bans.Open(r.Session, r.Channel, r.Listing);
        };
        Bans.Dismissed += (_, _) => Prompt.FocusInput();
        Channels.JoinRequested += (_, r) => sessions.OpenChannel(r.Session, r.Channel);
        Channels.Dismissed += (_, _) => Prompt.FocusInput();
        // Tunnel: shortcuts must win over the focused text box (Alt+↑ would move its caret) without blocking typing.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, _) => _swallowText = false, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnWindowTextInput, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        SetUpPaneGrips();
        Nicks.HasMembersChanged += (_, _) => UpdateNicks();
        Nicks.CommandRequested += (_, command) =>
        {
            if (sessions.Active is { Kind: BufferKind.Channel } channel)
                _ = Guard(command, () => { commands.Execute(channel, command); return Task.CompletedTask; });
        };
        Nicks.NickActivated += (_, nick) =>
        {
            if (SessionOf(sessions.Active) is { } s && IrcTargets.IsValidTarget(nick)) sessions.Active = s.OpenQuery(nick);
        };

        // Connect commands run as if typed in the network's server buffer; the guard's label never holds their text.
        void Watch(NetworkSession s)
        {
            WatchBuffers(s);
            s.ConnectCommandDue += (_, command) =>
                _ = Guard("Comando de conexión", () => { commands.Execute(s.ServerBuffer, command); return Task.CompletedTask; });
        }
        foreach (var s in sessions.Sessions) Watch(s);
        sessions.Sessions.CollectionChanged += (_, e) =>
        {
            foreach (NetworkSession s in e.NewItems ?? Array.Empty<NetworkSession>()) Watch(s);
        };

        sessions.Active ??= sessions.Sessions.FirstOrDefault(s => s.Entry.AutoConnect)?.ServerBuffer
                            ?? sessions.Sessions.FirstOrDefault()?.ServerBuffer;
        UpdateNicks();

        Opened += (_, _) =>
        {
            Prompt.FocusInput();
            // First start: the moderation notice comes before anything else (import, connections, nick prompt).
            if (askTerms && !_config.AcceptedTerms)
                _ = Guard("Aviso de moderación", async () =>
                {
                    if (await AskTermsAsync()) Start();
                    else Close();
                });
            else Start();
        };
        void Start()
        {
            Prompt.FocusInput();
            // Halloy's servers, once (before connecting: imported networks never auto-connect).
            if (_halloyConfigPath is not null)
            {
                try { HalloyImporter.AutoImport(sessions, _config, _halloyConfigPath, _save); }
                catch (Exception ex) { CrashLog.Write("Importar redes de Halloy", ex); }
            }
            // First start: the default networks do not connect by themselves, so their server buffers say how.
            sessions.ShowConnectHints();
            if (_autoConnect) _ = Guard("Conectar al iniciar", ConnectAtStartAsync);
            if (_config.ShowNetworkListOnStart) Dispatcher.UIThread.Post(OpenNetworkList);
        }
        // The first close is held until every network got its QUIT (at most QuitOnCloseTimeout), then repeated.
        bool quitSent = false;
        Closing += async (_, e) =>
        {
            if (quitSent) return;
            quitSent = true;
            e.Cancel = true;
            try { await sessions.QuitAllAsync().WaitAsync(QuitOnCloseTimeout); }
            catch (TimeoutException) { }
            catch (Exception ex) { CrashLog.Write("QUIT al cerrar", ex); }
            Dispatcher.UIThread.Post(Close);
        };
        Closed += (_, _) => sessions.Dispose();
    }

    public SessionManager Sessions { get; }

    // The user picks Halloy's config.toml (in the sandbox the picker grants access to just that file); null: cancelled.
    private async Task<Stream?> PickHalloyConfigAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Elige config.toml de Halloy (~/Library/Application Support/halloy; ⌘⇧G para ir a una ruta)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Configuración de Halloy") { Patterns = ["*.toml"] }],
        });
        return files.Count == 0 ? null : await files[0].OpenReadAsync();
    }

    private void ToggleSound()
    {
        _config.Sound = !_config.Sound;
        _save(_config);
        if (Sessions.Active is { } b)
            b.Add(new BufferLine(Sessions.Time.GetUtcNow(), LineKind.System, "", _config.Sound ? "sonido activado" : "sonido desactivado",
                IsSelf: false, IsHistory: false, IsMention: false));
    }

    private void ToggleNotifications()
    {
        _config.Notifications = !_config.Notifications;
        _save(_config);
        if (Sessions.Active is { } b) Say(b, _config.Notifications ? "notificaciones activadas" : "notificaciones desactivadas");
    }

    private void ToggleHideJoinParts()
    {
        _config.HideJoinParts = !_config.HideJoinParts;
        _save(_config);
        View.HideJoinParts = _config.HideJoinParts;
        if (Sessions.Active is { } b)
            Say(b, _config.HideJoinParts ? "entradas y salidas ocultas (salvo de quien habló hace poco)" : "entradas y salidas mostradas");
    }

    private void ToggleMircColors()
    {
        _config.MircColors = !_config.MircColors;
        _save(_config);
        View.ShowFormatting = _config.MircColors;
        if (Sessions.Active is { } b)
            b.Add(new BufferLine(Sessions.Time.GetUtcNow(), LineKind.System, "", _config.MircColors ? "colores mIRC mostrados" : "colores mIRC quitados",
                IsSelf: false, IsHistory: false, IsMention: false));
    }

    private void ToggleLog()
    {
        _config.Log = !_config.Log;
        _save(_config);
        if (Sessions.Active is { } b)
            b.Add(new BufferLine(Sessions.Time.GetUtcNow(), LineKind.System, "", _config.Log ? "log activado" : "log desactivado",
                IsSelf: false, IsHistory: false, IsMention: false));
    }

    private void OpenLogFolder()
    {
        if (SystemOpen.Folder(ChatLog.DefaultRoot)) return;
        if (Sessions.Active is { } b)
            b.Add(new BufferLine(Sessions.Time.GetUtcNow(), LineKind.System, "", "no se pudo abrir la carpeta de logs",
                IsSelf: false, IsHistory: false, IsMention: false));
    }

    /// <summary>Use the macOS shortcuts (⌘, Option left for typing) instead of Alt; defaults to the running OS (tests set it).</summary>
    public bool MacShortcuts { get; set; } = OperatingSystem.IsMacOS();

    /// <summary>Sets the accent colour (<c>#RRGGBB</c>) everywhere at once and saves it; invalid colours are ignored.</summary>
    public void ApplyAccent(string hex)
    {
        if (!SetAccent(hex)) return;
        _config.Accent = hex;
        _save(_config);
    }

    /// <summary>Opens the Ctrl+K palette, or closes it when it is open.</summary>
    public void TogglePalette()
    {
        if (Channels.IsOpen || Bans.IsOpen) return;    // the channel and ban lists are modal
        if (Palette.IsOpen) Palette.Close();
        else Palette.Open();
    }

    /// <summary>Does what <paramref name="action"/> says; the palette closes first.</summary>
    public void RunShortcut(ShortcutAction action)
    {
        if (action.Kind != ShortcutKind.OpenPalette) Palette.Close();
        switch (action.Kind)
        {
            case ShortcutKind.OpenPalette:
                TogglePalette();
                break;
            case ShortcutKind.GoToBuffer:
                if (SessionOf(Sessions.Active) is { } s && Sessions.BufferByIndex(s, action.Index ?? 0) is { } b)
                    Sessions.Active = b;
                break;
            case ShortcutKind.Prev:
                Sessions.Step(-1);
                break;
            case ShortcutKind.Next:
                Sessions.Step(+1);
                break;
            case ShortcutKind.ToggleNicks:
                ToggleNicks();
                break;
            case ShortcutKind.AddNetwork:
                _ = Guard("Agregar red", () => OpenNetworkDialogAsync(null));
                break;
            case ShortcutKind.Search:
                View.OpenSearch();
                break;
            case ShortcutKind.JumpActivity:
                if (ActivityJump.Next(Sessions) is { } next) Sessions.Active = next;
                break;
            case ShortcutKind.Copy:
                _ = View.CopySelectionAsync();
                break;
            case ShortcutKind.NetworkList:
                OpenNetworkList();
                break;
        }
    }

    /// <summary>Shows or hides the nick list.</summary>
    public void ToggleNicks()
    {
        _showNicks = !_showNicks;
        UpdateNicks();
    }

    private static bool SetAccent(string hex)
    {
        if (!Color.TryParse(hex, out var color) || Application.Current is not { } app) return false;
        app.Resources["AccentBrush"] = new SolidColorBrush(color);
        return true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        _swallowText = false;
        if (Channels.IsOpen)
        {
            // The channel list is modal: ↑↓/Enter/Esc go to it wherever the focus is, and no shortcut runs.
            if (e.Key is Key.Up or Key.Down or Key.Enter or Key.Escape)
            {
                e.Handled = true;
                Channels.HandleKey(e.Key);
            }
            return;
        }
        if (Bans.IsOpen)
        {
            // The ban list is modal like the channel list: ↑↓/Enter/Esc go to it wherever the focus is.
            if (e.Key is Key.Up or Key.Down or Key.Enter or Key.Escape)
            {
                e.Handled = true;
                Bans.HandleKey(e.Key);
            }
            return;
        }
        if (Palette.IsOpen && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // Wherever the focus went (a click on the overlay), Esc closes the palette.
            e.Handled = true;
            Palette.Close();
            return;
        }
        if (Shortcuts.Map(e.Key, e.KeyModifiers, MacShortcuts) is not { } action) return;
        // With the palette open, without buffer text selected, or with text selected in the focused text box (prompt, search field), ⌘C / Ctrl+C copies from the text box.
        if (action.Kind == ShortcutKind.Copy
            && (Palette.IsOpen || !View.HasSelection || FocusManager?.GetFocusedElement() is TextBox { SelectionStart: var a, SelectionEnd: var b } && a != b)) return;
        e.Handled = true;
        _swallowText = true;
        RunShortcut(action);
    }

    private void OnWindowTextInput(object? sender, TextInputEventArgs e)
    {
        if (_swallowText) e.Handled = true;
    }

    /// <summary>
    /// A click outside the open palette closes it (the Ctrl+K button toggles it itself); one outside the channel or
    /// ban list closes that list, so Enter in the prompt afterwards sends instead of joining.
    /// </summary>
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual v) return;
        if (Channels.IsOpen && !Within(Channels, v)) Channels.Close();
        if (Bans.IsOpen && !Within(Bans, v)) Bans.Close();
        if (!Palette.IsOpen) return;
        if (Within(Palette, v) || Within(Tree.PaletteButton, v)) return;
        Palette.Close();
    }

    private static bool Within(Visual container, Visual v) => ReferenceEquals(container, v) || container.IsVisualAncestorOf(v);

    /// <summary>IRC events reach the model through this: inline on the UI thread, posted from any other.</summary>
    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    // The saved widths are the user's preference; the applied widths are always the preference clamped to the window.
    private double _treePref, _nicksPref;

    private void ApplyPaneWidths()
    {
        double window = Bounds.Width > 0 ? Bounds.Width : double.IsFinite(Width) && Width > 0 ? Width : 0;
        var (tree, nicks) = window > 0
            ? PaneWidths.Apply(window, _treePref, _nicksPref, Nicks.IsVisible)
            : (PaneWidths.Clamp(PaneWidths.Tree, _treePref), PaneWidths.Clamp(PaneWidths.Nicks, _nicksPref));
        Tree.Width = tree;
        Nicks.Width = nicks;
    }

    private void SetUpPaneGrips()
    {
        _treePref = PaneWidths.Clamp(PaneWidths.Tree, _config.TreeWidth);
        _nicksPref = PaneWidths.Clamp(PaneWidths.Nicks, _config.NicksWidth);
        ApplyPaneWidths();
        SizeChanged += (_, _) => ApplyPaneWidths();

        Tree.Grip.Target = Tree;
        Tree.Grip.Limits = PaneWidths.Tree;
        Tree.Grip.GrowsToTheRight = true;
        Tree.Grip.MaxNow = () => PaneWidths.EffectiveMax(PaneWidths.Tree, Bounds.Width, Nicks.IsVisible ? Nicks.Width : 0);
        Tree.Grip.WidthCommitted += (_, w) =>
        {
            _treePref = w; _config.TreeWidth = w; _save(_config);
            ApplyPaneWidths();                         // a reset must still leave the buffer its 320 px
        };

        Nicks.Grip.Target = Nicks;
        Nicks.Grip.Limits = PaneWidths.Nicks;
        Nicks.Grip.GrowsToTheRight = false;
        Nicks.Grip.MaxNow = () => PaneWidths.EffectiveMax(PaneWidths.Nicks, Bounds.Width, Tree.Width);
        Nicks.Grip.WidthCommitted += (_, w) =>
        {
            _nicksPref = w; _config.NicksWidth = w; _save(_config);
            ApplyPaneWidths();
        };
    }

    private void UpdateNicks()
    {
        Nicks.IsVisible = _showNicks && Nicks.HasMembers;
        if (_treePref > 0) ApplyPaneWidths();          // showing the list may take room from the tree
        View.NicksShown = _showNicks;
    }

    /// <summary>A clicked URL opens in the browser (only the schemes <see cref="LinkPolicy"/> allows); a channel opens or is joined.</summary>
    private void OpenLink(Views.LinkActivation a)
    {
        switch (a.Link.Kind)
        {
            case LinkKind.Url:
                if (LinkPolicy.ToUri(a.Link.Target) is not { } uri || !_launcher.Open(uri)) Say(a.Buffer, "no se pudo abrir el enlace");
                break;
            case LinkKind.Channel:
                if (SessionOf(a.Buffer) is { } s) Sessions.OpenChannel(s, a.Link.Target);
                break;
            case LinkKind.Action:
                if (!Enum.TryParse<LineAction>(a.Link.Target, out var act) || SessionOf(a.Buffer) is not { } owner) break;
                if (act == LineAction.SaveNetwork) Sessions.SaveTemporary(owner);
                else if (act == LineAction.SaveNick) Sessions.SaveNick(owner);
                else if (act != LineAction.None) owner.RunLineAction(act, a.Link.ActionId);
                break;
        }
    }

    private sealed class NoLinkLauncher : ILinkLauncher
    {
        public bool Open(Uri uri) => false;
    }

    private NetworkSession? SessionOf(Buffer? b) =>
        b is null ? null : Sessions.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, b) || s.Buffers.Contains(b));

    /// <summary>A channel or query that opens while its network's server buffer is on screen comes to the front.</summary>
    private void WatchBuffers(NetworkSession s)
    {
        s.Buffers.CollectionChanged += (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null) return;
            if (Sessions.Active is null || ReferenceEquals(Sessions.Active, s.ServerBuffer))
                Sessions.Active = (Buffer)e.NewItems[0]!;
        };
    }

    // ---- networks -----------------------------------------------------------

    /// <summary>Connects <paramref name="s"/>, after the nick prompt when it needs it.</summary>
    private async Task<bool> ConnectNetworkAsync(NetworkSession s)
    {
        Sessions.Active = s.ServerBuffer;
        if (!await EnsureNickAsync([s])) return false;
        await Sessions.ConnectAsync(s);
        return true;
    }

    /// <summary>Removes <paramref name="s"/> and its saved settings and passwords, after the user confirms.</summary>
    private async Task RemoveNetworkAsync(NetworkSession s, Window? owner = null)
    {
        if (!await Views.ConfirmDialog.AskAsync(owner ?? this, Presentation.UiText.RemoveNetworkQuestion(s.Entry.Name), "eliminar"))
            return;
        await Sessions.RemoveNetworkAsync(s);
    }

    /// <summary>
    /// Opens the network dialog to add a network (<paramref name="editing"/> null) or edit <paramref name="editing"/>;
    /// when it is saved, adds or updates the network, saves the config (identity included) and connects it.
    /// </summary>
    private async Task OpenNetworkDialogAsync(NetworkSession? editing, Window? owner = null)
    {
        var original = editing?.Entry;
        // A /connect network reaches the config only through [guardar red]; the dialog would save it silently.
        if (editing is { IsSaved: false })
        {
            Say(editing.ServerBuffer, "guarda la red para poder editarla");
            return;
        }
        var liveNames = Sessions.Sessions.Where(x => !ReferenceEquals(x.Entry, original)).Select(x => x.Entry.Name);
        if (await NetworkDialog.ShowAsync(owner ?? this, _config, original, liveNames) is not { } edited) return;

        var s = editing;
        if (s is null || !Sessions.Sessions.Contains(s))
            s = Sessions.AddNetwork(edited);
        else if (!edited.SameSettings(original!))
            await Sessions.UpdateNetworkAsync(s, edited);
        _save(_config);                                // nick, user, real name

        Sessions.Active = s.ServerBuffer;
        if (!await EnsureNickAsync([s])) return;
        await Sessions.ConnectAsync(s);
    }

    // ---- moderation notice ----------------------------------------------------

    /// <summary>Raised when the moderation notice opens (the checks answer it).</summary>
    public event EventHandler<Views.TermsDialog>? TermsDialogOpened;

    /// <summary>Shows the moderation notice; true (and saved) when the user accepts it.</summary>
    private async Task<bool> AskTermsAsync()
    {
        var dialog = new Views.TermsDialog();
        var shown = dialog.ShowDialog<bool>(this);
        TermsDialogOpened?.Invoke(this, dialog);
        if (!await shown) return false;
        _config.AcceptedTerms = true;
        _save(_config);
        return true;
    }

    /// <summary>Prepares an abuse report with no nick (menu Ayuda): as /report in the active buffer, else a bare mail.</summary>
    private void ReportAbuse(CommandProcessor commands)
    {
        if (Sessions.Active is not null) RunCommand(commands, "/report");
        else _launcher.Open(new Uri(AbuseReport.MailTo("", "", null, null, [])));
    }

    /// <summary>"soporte / contacto": a mail to the support address; says so in the buffer when no mail app opened.</summary>
    private void OpenSupport()
    {
        if (!_launcher.Open(AppInfo.SupportMailTo) && Sessions.Active is { } b)
            Say(b, $"no se pudo abrir tu correo · escribe a {AppInfo.SupportEmail} o {AppInfo.SupportUrl}");
    }

    // ---- nick prompt ----------------------------------------------------------

    // One prompt at a time: a second connection asked for meanwhile waits for the same answer.
    private Task<bool>? _nickPrompt;

    /// <summary>Raised when the nick prompt opens (the checks answer it).</summary>
    public event EventHandler<Views.NickPromptDialog>? NickPromptOpened;

    /// <summary>
    /// Every connection goes through here: when one of <paramref name="networks"/> (null: a <c>/connect</c> network)
    /// uses the shared nick and the user never chose it, asks for it once ("elige tu nick") and saves it. False:
    /// cancelled, do not connect.
    /// </summary>
    private Task<bool> EnsureNickAsync(IReadOnlyCollection<NetworkSession>? networks)
    {
        if (!_config.NickUnset || networks is not null && !networks.Any(n => n.UsesSharedNick)) return Task.FromResult(true);
        if (_nickPrompt is null || _nickPrompt.IsCompleted) _nickPrompt = AskNickAsync();
        return _nickPrompt;
    }

    private async Task<bool> AskNickAsync()
    {
        var dialog = new Views.NickPromptDialog(Views.NickPromptDialog.Suggestion());
        var shown = dialog.ShowDialog<string?>(this);
        NickPromptOpened?.Invoke(this, dialog);
        if (await shown is not { } nick) return false;
        _config.Nick = nick;
        _save(_config);
        return true;
    }

    /// <summary>The networks marked to connect at start, after the nick prompt when they need it.</summary>
    private async Task ConnectAtStartAsync()
    {
        var auto = Sessions.Sessions.Where(x => x.Entry.AutoConnect).ToList();
        if (auto.Count == 0 || !await EnsureNickAsync(auto)) return;
        await Sessions.ConnectAutoAsync();
    }

    private static void Say(Buffer b, string text) =>
        b.Add(new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", text, IsSelf: false, IsHistory: false, IsMention: false));

    private async Task Guard(string what, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            CrashLog.Write(what, ex);
            if (Sessions.Active is { } b) Say(b, $"{what}: {ex.Message}");
        }
    }
}
