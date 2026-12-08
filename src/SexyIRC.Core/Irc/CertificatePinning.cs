using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SexyIRC.Core.Irc;

/// <summary>SHA-256 certificate fingerprint helpers for trust-on-first-use pinning.</summary>
public static class CertificatePinning
{
    /// <summary>SHA-256 of the certificate as uppercase hex separated by ':' (AB:CD:...).</summary>
    public static string Fingerprint(X509Certificate cert)
    {
        ArgumentNullException.ThrowIfNull(cert);
        return Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).WithColons();
    }

    /// <summary>True when the certificate's fingerprint equals <paramref name="expected"/> (case, ':' and spaces ignored).</summary>
    public static bool Matches(X509Certificate cert, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return false;
        return Normalize(Fingerprint(cert)) == Normalize(expected);
    }

    /// <summary>Opens a TLS connection accepting any certificate and returns its fingerprint.</summary>
    public static async Task<string> ProbeAsync(string host, int port, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        string? fingerprint = null;
        using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
        {
            if (cert is not null) fingerprint = Fingerprint(cert);
            return true;
        });
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false);
        return fingerprint ?? throw new InvalidOperationException("Server presented no certificate.");
    }

    private static string Normalize(string s)
        => s.Replace(":", "").Replace(" ", "").ToUpperInvariant();

    private static string WithColons(this string hex)
        => string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
}
