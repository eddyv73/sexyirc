using Avalonia.Controls;

namespace SexyIRC.App.Views;

/// <summary>A terminal-styled yes/no question; closes with true only when the user confirms.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(false);
        ConfirmButton.Click += (_, _) => Close(true);
    }

    public ConfirmDialog(string message, string confirm) : this()
    {
        MessageText.Text = message;
        ConfirmText.Text = $"[{confirm}]";
    }

    /// <summary>Asks <paramref name="message"/> modally over <paramref name="owner"/>; true when confirmed.</summary>
    public static Task<bool> AskAsync(Window owner, string message, string confirm) =>
        new ConfirmDialog(message, confirm).ShowDialog<bool>(owner);
}
