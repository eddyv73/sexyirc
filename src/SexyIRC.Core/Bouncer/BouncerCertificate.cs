using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SexyIRC.Core.Bouncer;

/// <summary>Self-signed TLS certificate for the bouncer listener, persisted as <c>bouncer.pfx</c>.</summary>
public static class BouncerCertificate
{
    public static string PfxPath(string directory) => Path.Combine(directory, "bouncer.pfx");

    public static X509Certificate2 LoadOrCreate(string directory)
    {
        var path = PfxPath(directory);
        if (!File.Exists(path))
        {
            OwnerOnly.CreateDirectory(directory);
            Create(path);
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.Exportable);
    }

    private static void Create(string path)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=sexyirc-bouncer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // serverAuth

        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var pfx = cert.Export(X509ContentType.Pfx);

        if (!OperatingSystem.IsWindows())
        {
            using var fs = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            fs.Write(pfx);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        else
        {
            File.WriteAllBytes(path, pfx);
        }
    }
}
