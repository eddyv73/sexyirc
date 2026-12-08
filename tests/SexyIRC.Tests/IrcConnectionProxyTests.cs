using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Xunit;

namespace SexyIRC.Tests;

public class IrcConnectionProxyTests
{
    private static X509Certificate2 MakeCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    [Fact]
    public async Task Plain_ThroughProxy_ReceivesLines()
    {
        await using var fake = new FakeSocks5Server(new());
        var opts = new IrcConnectionOptions { Host = "irc.homelab.example", Port = 6667, UseTls = false, Nick = "nova",
            Proxy = new Socks5Proxy("127.0.0.1", fake.Port) };
        await using var conn = new IrcConnection(opts);
        var got = new TaskCompletionSource<IrcMessage>();
        conn.MessageReceived += (_, e) => got.TrySetResult(e.Message);
        await conn.ConnectAsync();
        Assert.Equal(("irc.homelab.example", 6667), (fake.RequestedHost, fake.RequestedPort));
        await (await fake.Tunnel).WriteAsync(":srv 001 nova :Welcome\r\n"u8.ToArray());
        Assert.Equal("001", (await got.Task.WaitAsync(TimeSpan.FromSeconds(5))).Command);
    }

    [Fact]
    public async Task Tls_ThroughProxy_UsesTheIrcHostAsSni()
    {
        using var cert = MakeCert();
        await using var fake = new FakeSocks5Server(new());
        var opts = new IrcConnectionOptions { Host = "irc.homelab.example", Port = 6697, UseTls = true, AllowInvalidCertificate = true,
            Nick = "nova", Proxy = new Socks5Proxy("127.0.0.1", fake.Port) };
        await using var conn = new IrcConnection(opts);
        var got = new TaskCompletionSource<IrcMessage>();
        conn.MessageReceived += (_, e) => got.TrySetResult(e.Message);
        string? sni = null;
        var server = Task.Run(async () =>
        {
            using var ssl = new SslStream(await fake.Tunnel);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateSelectionCallback = (_, hostName) => { sni = hostName; return cert; },
            });
            await ssl.WriteAsync(":srv 001 nova :Welcome\r\n"u8.ToArray());
            await ssl.FlushAsync();
            await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        });
        await conn.ConnectAsync();
        Assert.Equal("001", (await got.Task.WaitAsync(TimeSpan.FromSeconds(5))).Command);
        await server;
        Assert.Equal("irc.homelab.example", sni);
    }

    [Fact]
    public async Task ProxyRefusal_FailsTheClient_WithTheSpanishMessage()
    {
        await using var fake = new FakeSocks5Server(new(Reply: 0x05));
        await using var client = new IrcClient(new IrcConnectionOptions { Host = "irc.homelab.example", Port = 6667, UseTls = false,
            Nick = "nova", Proxy = new Socks5Proxy("127.0.0.1", fake.Port) });
        var failed = new TaskCompletionSource<string?>();
        client.StateChanged += (_, e) => { if (e.State == ConnectionState.Failed) failed.TrySetResult(e.Detail); };
        await client.ConnectAsync();
        Assert.Equal("proxy socks5: conexión rechazada", await failed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public async Task InvalidProxyPort_IsASpanishSocks5Exception(int port)
    {
        await using var conn = new IrcConnection(new IrcConnectionOptions { Host = "irc.homelab.example", Port = 6667, UseTls = false,
            Nick = "nova", Proxy = new Socks5Proxy("127.0.0.1", port) });
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() => conn.ConnectAsync());
        Assert.StartsWith("proxy socks5: ", ex.Message);
    }

    [Fact]
    public async Task BlankProxyUser_MeansNoAuthentication()
    {
        await using var fake = new FakeSocks5Server(new());
        await using var conn = new IrcConnection(new IrcConnectionOptions { Host = "irc.homelab.example", Port = 6667, UseTls = false,
            Nick = "nova", Proxy = new Socks5Proxy("127.0.0.1", fake.Port, "  ", "") });
        await conn.ConnectAsync();
        Assert.Null(fake.User);
    }

    [Fact]
    public async Task Direct_LocalAddress_IsLoopback()
    {
        await using var server = new FakeIrcServer();
        await using var client = new IrcClient(new IrcConnectionOptions { Host = "127.0.0.1", Port = server.Port, UseTls = false, Nick = "nova" });
        Assert.Null(client.LocalAddress);
        await client.ConnectAsync();
        await server.AcceptAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(IPAddress.Loopback, client.LocalAddress);
    }
}
