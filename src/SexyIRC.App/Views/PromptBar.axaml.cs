using System.ComponentModel;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>
/// "&lt;nick&gt;@&lt;red&gt;:&lt;buffer&gt; ›" and the input line: Enter runs it through <see cref="CommandProcessor"/>,
/// Tab completes nicks, #channels and /commands (<see cref="NickCompleter"/>), ↑/↓ walk what was sent in the buffer
/// (<see cref="InputHistory"/>), PageUp/PageDown scroll the buffer a page and Ctrl+End (⌘End on macOS) jumps to its
/// newest line. A paste of more than <see cref="PastePolicy.MaxLines"/> lines asks first.
/// </summary>
public partial class PromptBar : UserControl
{
    private readonly NickCompleter _completer = new();
    private readonly Dictionary<Buffer, InputHistory> _history = new(ReferenceEqualityComparer.Instance);
    private SessionManager? _sessions;
    private CommandProcessor? _commands;
    private NetworkSession? _session;
    private Buffer? _watched;

    public PromptBar()
    {
        InitializeComponent();
        // Tunnel: Tab must be seen before focus navigation takes it.
        Input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        Input.AddHandler(TextBox.PastingFromClipboardEvent, OnPasting);
        Confirm = (message, confirm) => TopLevel.GetTopLevel(this) is Window owner
            ? ConfirmDialog.AskAsync(owner, message, confirm)
            : Task.FromResult(false);
    }

    public void Attach(SessionManager sessions, CommandProcessor commands)
    {
        _sessions = sessions;
        _commands = commands;
        sessions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.Active)) Follow();
        };
        Follow();
    }

    /// <summary>Moves the keyboard focus to the input line.</summary>
    public void FocusInput() => Input.Focus();

    /// <summary>Replaces the input with <paramref name="text"/> (a palette command), caret at the end, and focuses it.</summary>
    public void SetInput(string text)
    {
        Input.Text = text;
        Input.CaretIndex = text.Length;
        _completer.Reset();
        Input.Focus();
    }

    public string InputText => Input.Text ?? "";

    /// <summary>PageUp (-1) or PageDown (+1) in the prompt: the window scrolls the buffer a page.</summary>
    public event EventHandler<int>? PageRequested;

    /// <summary>Ctrl+End (⌘End on macOS) in the prompt: the window jumps to the newest line.</summary>
    public event EventHandler? BottomRequested;

    /// <summary>
    /// Asks the user a yes/no question with a confirm label (default: <see cref="ConfirmDialog"/> over the window);
    /// the checks swap it.
    /// </summary>
    public Func<string, string, Task<bool>> Confirm { get; set; }

    /// <summary>What was sent from the prompt in <paramref name="b"/> (empty when nothing was).</summary>
    public IReadOnlyList<string> HistoryOf(Buffer b) => _history.TryGetValue(b, out var h) ? h.Entries : [];

    private InputHistory History(Buffer b)
    {
        if (!_history.TryGetValue(b, out var h)) _history[b] = h = new InputHistory();
        return h;
    }
    private void Follow()
    {
        if (_session is not null) _session.PropertyChanged -= OnSessionChanged;
        var active = _sessions?.Active;
        if (_watched is not null) _watched.PropertyChanged -= OnActiveChanged;
        _watched = active;
        if (_watched is not null) _watched.PropertyChanged += OnActiveChanged;
        _session = active is null ? null : _sessions!.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, active) || s.Buffers.Contains(active));
        if (_session is not null) _session.PropertyChanged += OnSessionChanged;
        _completer.Reset();
        foreach (var h in _history.Values) h.StopWalking();
        // Closed buffers take their history with them.
        if (_sessions is not null && _history.Count > 0)
        {
            var open = _sessions.AllBuffers.ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var gone in _history.Keys.Where(b => !open.Contains(b)).ToList()) _history.Remove(gone);
        }
        UpdateLabel();
    }

    private void OnActiveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Buffer.IsJoined)) UpdateLabel();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NetworkSession.Nick) or nameof(NetworkSession.Entry)) UpdateLabel();
    }

    private void UpdateLabel()
    {
        var active = _sessions?.Active;
        NickText.Text = _session?.Nick ?? "";
        WhereText.Text = active is null ? "" : UiText.PromptWhere(active);
        Input.IsEnabled = active is not null;
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Submit();
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                Complete();
                break;
            case Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                _completer.Reset();
                WalkHistory(e.Key == Key.Up);
                break;
            case Key.PageUp or Key.PageDown when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                PageRequested?.Invoke(this, e.Key == Key.PageUp ? -1 : 1);
                break;
            case Key.End when e.KeyModifiers == KeyModifiers.Control || (OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Meta):
                e.Handled = true;
                BottomRequested?.Invoke(this, EventArgs.Empty);
                break;
            default:
                if (e.Key is not (Key.LeftShift or Key.RightShift)) _completer.Reset();
                break;
        }
    }

    // Multi-line pastes become separate messages; a single line is inserted at the caret, replacing the selection.
    private async void OnPasting(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        try
        {
            var text = TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
            if (string.IsNullOrEmpty(text) || _sessions?.Active is not { } active || _commands is null) return;
            var decision = _commands.Paste(active, text);
            if (decision.Kind == PasteKind.Insert && decision.Lines.Count == 1) Input.SelectedText = decision.Lines[0];
            if (decision.Kind == PasteKind.Confirm
                && await Confirm(PastePolicy.Question(decision.Lines.Count, active.Name), "enviar"))
                _commands.SendPaste(active, decision.Lines);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Paste", ex);
        }
    }

    private void Submit()
    {
        string text = Input.Text ?? "";
        if (string.IsNullOrWhiteSpace(text) || _sessions?.Active is not { } active || _commands is null) return;
        Input.Text = "";
        _completer.Reset();
        History(active).Add(text);
        try
        {
            _commands.Execute(active, text);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Prompt", ex);
        }
    }

    private void WalkHistory(bool older)
    {
        if (_sessions?.Active is not { } b) return;
        var h = History(b);
        var text = older ? h.Older(Input.Text ?? "") : h.Newer();
        if (text is null) return;
        Input.Text = text;
        Input.CaretIndex = text.Length;
    }

    private void Complete()
    {
        if (_sessions?.Active is not { } b) return;
        var result = _completer.Complete(Input.Text ?? "", Input.CaretIndex, SourceOf(b));
        if (result is not { } r) return;
        Input.Text = r.Text;
        Input.CaretIndex = r.Caret;
    }

    // Built when a Tab starts a completion (the completer keeps the matches while cycling).
    private CompletionSource SourceOf(Buffer b)
    {
        IReadOnlyList<string> nicks = b.Kind switch
        {
            BufferKind.Channel => NickCompleter.OrderNicks(_session?.UsersOf(b).Select(u => u.Nick).ToList() ?? [], b.Lines, _session?.Nick ?? ""),
            BufferKind.Query => [b.Name],
            _ => [],
        };
        var channels = _session?.Buffers.Where(x => x.Kind == BufferKind.Channel).Select(x => x.Name).ToList() ?? [];
        // The active channel first: "#" + Tab is most often the channel itself.
        if (b.Kind == BufferKind.Channel)
        {
            channels.Remove(b.Name);
            channels.Insert(0, b.Name);
        }
        var commands = CommandCatalog.All.Select(c => c.Name).ToList();
        return new CompletionSource(nicks, channels, commands);
    }
}
