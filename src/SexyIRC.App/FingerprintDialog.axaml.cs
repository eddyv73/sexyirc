using Avalonia.Controls;
using Avalonia.Interactivity;
using SexyIRC.Core.Irc;

namespace SexyIRC.App;

/// <summary>
/// First-use confirmation of a bouncer's TLS certificate fingerprint (trust on first use).
/// Closes with true when the user confirms it matches what the bouncer shows.
/// </summary>
public partial class FingerprintDialog : Window
{
    public FingerprintDialog()
    {
        InitializeComponent();
    }

    private FingerprintDialog(string host, string fingerprint) : this()
    {
        MessageText.Text = $"Huella del bouncer en {host}:";
        FingerprintText.Text = fingerprint;
    }

    /// <summary>Shows the dialog modally over <paramref name="owner"/>; true when the user accepts.</summary>
    public static Task<bool> ShowAsync(Window owner, string host, string fingerprint)
        => new FingerprintDialog(host, fingerprint).ShowDialog<bool>(owner);

    /// <summary>
    /// Trust on first use: fetches the certificate fingerprint of the bouncer of <paramref name="n"/> and asks the user
    /// to compare it with the one the bouncer prints; stores it in <paramref name="n"/> when accepted. Progress and
    /// errors go to <paramref name="report"/> (empty text clears it).
    /// </summary>
    public static async Task<bool> ConfirmBouncerAsync(Window owner, NetworkEntry n, Action<string> report)
    {
        string fingerprint;
        report($"Obteniendo la huella de {n.BouncerHost}...");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            fingerprint = await CertificatePinning.ProbeAsync(n.BouncerHost, n.BouncerPort, cts.Token);
        }
        catch (Exception ex)
        {
            report($"No se pudo contactar con el bouncer: {ex.Message}");
            return false;
        }

        report("");
        if (!await ShowAsync(owner, n.BouncerHost, fingerprint))
            return false;
        n.BouncerFingerprint = fingerprint;
        return true;
    }

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
