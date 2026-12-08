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
/// Tab completes nicks of the buffer.
/// </summary>
public partial class PromptBar : UserControl
{
    private readonly NickCompleter _completer = new();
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
        try
        {
            _commands.Execute(active, text);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Prompt", ex);
        }
    }

    private void Complete()
    {
        if (_sessions?.Active is not { } b) return;
        var result = _completer.Complete(Input.Text ?? "", Input.CaretIndex, NicksOf(b));
        if (result is not { } r) return;
        Input.Text = r.Text;
        Input.CaretIndex = r.Caret;
    }

    private IReadOnlyList<string> NicksOf(Buffer b) => b.Kind switch
    {
        BufferKind.Channel => _session?.UsersOf(b).Select(u => u.Nick).ToList() ?? [],
        BufferKind.Query => [b.Name],
        _ => [],
    };
}
