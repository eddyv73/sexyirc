using SexyIRC.Core.Bouncer;

namespace SexyIRC.Tests;

public class BouncerCertificateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-cert-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void LoadOrCreate_SecondCall_ReturnsSameFingerprint()
    {
        using var a = BouncerCertificate.LoadOrCreate(_dir);
        using var b = BouncerCertificate.LoadOrCreate(_dir);
        Assert.Equal(a.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256),
                     b.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
        Assert.True(File.Exists(BouncerCertificate.PfxPath(_dir)));
    }

    [Fact]
    public void LoadOrCreate_HasPrivateKey_Subject_AndMode600()
    {
        using var c = BouncerCertificate.LoadOrCreate(_dir);
        Assert.True(c.HasPrivateKey);
        Assert.Equal("CN=sexyirc-bouncer", c.Subject);
        Assert.True(c.NotAfter > DateTime.UtcNow.AddYears(9));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(BouncerCertificate.PfxPath(_dir)));
    }
}
