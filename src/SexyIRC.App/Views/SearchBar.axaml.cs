using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace SexyIRC.App.Views;

/// <summary>
/// The Ctrl+F bar over the buffer: the search field, "n/m", ↑/↓ (or Enter/Shift+Enter) to move between matches and
/// Esc to close. The owner does the searching.
/// </summary>
public partial class SearchBar : UserControl
{
    public SearchBar()
    {
        InitializeComponent();
        Field.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        Field.TextChanged += (_, _) => TermChanged?.Invoke(this, Term);
        PrevButton.Click += (_, _) => MoveRequested?.Invoke(this, -1);
        NextButton.Click += (_, _) => MoveRequested?.Invoke(this, +1);
    }

    /// <summary>The text being searched for changed.</summary>
    public event EventHandler<string>? TermChanged;

    /// <summary>-1: previous (older) match, +1: next (newer) match.</summary>
    public event EventHandler<int>? MoveRequested;

    /// <summary>Raised when the bar closes.</summary>
    public event EventHandler? Dismissed;

    public string Term => IsVisible ? Field.Text ?? "" : "";

    /// <summary>Shows the bar (or keeps it) and puts the focus in the field with its text selected.</summary>
    public void Open()
    {
        IsVisible = true;
        Field.Focus();
        Field.SelectAll();
        Dispatcher.UIThread.Post(() => Field.Focus(), DispatcherPriority.Input);
        TermChanged?.Invoke(this, Term);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        TermChanged?.Invoke(this, "");
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Types <paramref name="text"/> in the field (tests and captures).</summary>
    public void SetTerm(string text) => Field.Text = text;

    /// <summary>"n/m" (1-based match among <paramref name="total"/>); empty while the field is empty.</summary>
    public void SetCount(int current, int total)
    {
        CountText.Text = string.IsNullOrEmpty(Field.Text) ? ""
            : string.Create(CultureInfo.InvariantCulture, $"{(total == 0 ? 0 : current + 1)}/{total}");
    }

    public string CountLabel => CountText.Text ?? "";

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                MoveRequested?.Invoke(this, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? +1 : -1);
                break;
            case Key.Up when e.KeyModifiers == KeyModifiers.None:
                MoveRequested?.Invoke(this, -1);
                break;
            case Key.Down when e.KeyModifiers == KeyModifiers.None:
                MoveRequested?.Invoke(this, +1);
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
