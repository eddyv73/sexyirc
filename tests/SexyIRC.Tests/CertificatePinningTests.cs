using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class CertificatePinningTests
{
    private static X509Certificate2 MakeCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    [Fact]
    public void Matches_IgnoresCaseAndSeparators()
    {
        using var cert = MakeCert();
        var fp = CertificatePinning.Fingerprint(cert);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fp);
        Assert.True(CertificatePinning.Matches(cert, fp));
        Assert.True(CertificatePinning.Matches(cert, fp.Replace(":", "").ToLowerInvariant()));
        Assert.True(CertificatePinning.Matches(cert, fp.Replace(":", " ").ToLowerInvariant()));
    }

    [Fact]
    public void Matches_FalseForOtherCert()
    {
        using var a = MakeCert();
        using var b = MakeCert();
        Assert.False(CertificatePinning.Matches(a, CertificatePinning.Fingerprint(b)));
        Assert.False(CertificatePinning.Matches(a, ""));
    }

    [Fact]
    public async Task ProbeAsync_ReturnsServerFingerprint()
    {
        using var cert = MakeCert();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var ssl = new SslStream(client.GetStream());
                await ssl.AuthenticateAsServerAsync(cert);
            });
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var fp = await CertificatePinning.ProbeAsync("localhost", port, cts.Token);
            Assert.Equal(CertificatePinning.Fingerprint(cert), fp);
            await server;
        }
        finally { listener.Stop(); }
    }
}
