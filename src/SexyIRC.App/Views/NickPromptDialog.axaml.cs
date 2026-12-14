using Avalonia.Controls;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Views;

/// <summary>
/// "elige tu nick": asked once, before the first connection that uses the shared nick. Closes with the nick (checked
/// with <see cref="IrcNick.Problem"/>, the reason shown in place of the hint), or null when cancelled.
/// </summary>
public partial class NickPromptDialog : Window
{
    public NickPromptDialog()
    {
        InitializeComponent();
        HeaderText.Text = UiText.NickPromptTitle;
        HintText.Text = UiText.NickPromptHint;
        CancelButton.Click += (_, _) => Close(null);
        ConnectButton.Click += (_, _) => TryAccept();
        NickBox.TextChanged += (_, _) => ShowProblem(null);
        Opened += (_, _) =>
        {
            NickBox.Focus();
            NickBox.SelectAll();
        };
    }

    /// <param name="suggestion">Filled in to start with (selected, so typing replaces it); empty for none.</param>
    public NickPromptDialog(string suggestion) : this() => NickBox.Text = suggestion;

    /// <summary>Accepts the typed nick if it is valid; otherwise shows why not and stays open. True when it closed.</summary>
    public bool TryAccept()
    {
        string nick = (NickBox.Text ?? "").Trim();
        if (IrcNick.Problem(nick) is { } problem)
        {
            ShowProblem(problem);
            NickBox.Focus();
            return false;
        }
        Close(nick);
        return true;
    }

    private void ShowProblem(string? problem)
    {
        ErrorText.Text = problem ?? "";
        ErrorText.IsVisible = problem is not null;
        HintText.IsVisible = problem is null;
    }

    /// <summary>Asks for the nick modally over <paramref name="owner"/>; null when cancelled.</summary>
    public static Task<string?> AskAsync(Window owner, string suggestion = "") =>
        new NickPromptDialog(suggestion).ShowDialog<string?>(owner);

    /// <summary>A starting suggestion: the account name when it is a valid nick, else nothing.</summary>
    public static string Suggestion()
    {
        string name = Environment.UserName.Trim().ToLowerInvariant();
        return IrcNick.IsValid(name) ? name : "";
    }
}
