using System.Net.Sockets;
using System.Security.Authentication;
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
    /// <summary>Where the user reads the bouncer's real fingerprint, to compare.</summary>
    public const string WhereToCompare =
        "en el bouncer: sexyirc-bouncer fingerprint (o journalctl -u sexyirc-bouncer | grep -i fingerprint)";

    /// <summary>Appended to every "could not reach the bouncer" message.</summary>
    public const string RunningHint = "¿está corriendo? systemctl status sexyirc-bouncer";

    public FingerprintDialog()
    {
        InitializeComponent();
        WhereText.Text = WhereToCompare;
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
            report(ProbeErrorText(ex, n.BouncerHost, n.BouncerPort));
            return false;
        }

        report("");
        if (!await ShowAsync(owner, n.BouncerHost, fingerprint))
            return false;
        n.BouncerFingerprint = fingerprint;
        return true;
    }

    /// <summary>
    /// Why the bouncer at <paramref name="host"/>:<paramref name="port"/> could not be reached, in Spanish by cause
    /// (unknown name, refused, no answer, TLS), with <see cref="RunningHint"/>.
    /// </summary>
    public static string ProbeErrorText(Exception ex, string host, int port)
    {
        string where = $"{host}:{port}";
        var socket = Chain(ex).OfType<SocketException>().FirstOrDefault();
        string cause = socket?.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                $"no se encuentra {host}: revisa la dirección del bouncer",
            SocketError.ConnectionRefused => $"{where} rechazó la conexión: revisa el puerto",
            SocketError.TimedOut => $"{where} no responde",
            SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown =>
                $"no hay ruta hasta {host}",
            _ when ex is OperationCanceledException or TimeoutException => $"{where} no responde",
            _ when Chain(ex).Any(e => e is AuthenticationException or IOException) =>
                $"falló el tls con {where}: ¿es el puerto del bouncer?",
            _ => $"no se pudo contactar con el bouncer en {where}",
        };
        return $"{cause} · {RunningHint}";
    }

    private static IEnumerable<Exception> Chain(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException) yield return ex;
    }

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
