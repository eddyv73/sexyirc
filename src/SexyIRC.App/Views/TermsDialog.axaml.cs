using Avalonia.Controls;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Views;

/// <summary>
/// The moderation notice of the first start: IRC networks are independent and not moderated by SexyIRC, how to ignore
/// and report. Closes with true on [acepto]; [salir] or closing the window is false (the app quits).
/// </summary>
public partial class TermsDialog : Window
{
    public TermsDialog()
    {
        InitializeComponent();
        HeaderText.Text = UiText.TermsTitle;
        MessageText.Text = UiText.TermsText;
        AcceptButton.Click += (_, _) => Close(true);
        QuitButton.Click += (_, _) => Close(false);
        Opened += (_, _) => AcceptButton.Focus();
    }
}
