using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>How a connection fails on loopback: timeouts, TLS against plain text, a refused certificate.</summary>
public class IrcConnectionFailureTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static IrcConnectionOptions Options(int port, bool tls, TimeSpan? connect = null, string? pin = null, bool allowInvalid = false) => new()
    {
        Host = "127.0.0.1",
        Port = port,
        UseTls = tls,
        Nick = "nova",
        ConnectTimeout = connect ?? TimeSpan.FromSeconds(10),
        CertificateFingerprint = pin,
        AllowInvalidCertificate = allowInvalid,
    };

    [Fact]
    public async Task Tls_AgainstASilentPlainServer_TimesOutDuringTls()
    {
        await using var server = new FakeIrcServer();
        await using var conn = new IrcConnection(Options(server.Port, tls: true, connect: TimeSpan.FromMilliseconds(400)));
        var connect = conn.ConnectAsync();
        _ = await server.AcceptAsync(Timeout);
        var ex = await Assert.ThrowsAsync<ConnectTimeoutException>(() => connect.WaitAsync(Timeout));
        Assert.True(ex.DuringTls);
    }

    [Fact]
    public async Task Tls_AgainstAPlainServerThatTalks_IsATlsFailureWithoutCertificate()
    {
        await using var server = new FakeIrcServer();
        await using var conn = new IrcConnection(Options(server.Port, tls: true));
        var connect = conn.ConnectAsync();
        var peer = await server.AcceptAsync(Timeout);
        await peer.SendAsync(":fake.server NOTICE * :*** Looking up your hostname...");
        peer.Drop();
        var ex = await Assert.ThrowsAsync<TlsFailureException>(() => connect.WaitAsync(Timeout));
        Assert.False(ex.CertificateSeen);
        Assert.False(ex.CertificateRejected);
    }

    [Fact]
    public async Task Tls_SelfSignedCertificate_IsRejectedWithItsErrors()
    {
        using var cert = MakeCert();
        var (port, server) = TlsServer(cert);
        await using var conn = new IrcConnection(Options(port, tls: true));
        var ex = await Assert.ThrowsAsync<TlsFailureException>(() => conn.ConnectAsync().WaitAsync(Timeout));
        Assert.True(ex.CertificateRejected);
        Assert.False(ex.Pinned);
        Assert.NotEqual(SslPolicyErrors.None, ex.CertificateErrors);
        await IgnoreErrors(server);
    }

    [Fact]
    public async Task Tls_PinnedFingerprintMismatch_IsRejectedAsPinned()
    {
        using var cert = MakeCert();
        using var other = MakeCert();
        var (port, server) = TlsServer(cert);
        await using var conn = new IrcConnection(Options(port, tls: true, pin: CertificatePinning.Fingerprint(other)));
        var ex = await Assert.ThrowsAsync<TlsFailureException>(() => conn.ConnectAsync().WaitAsync(Timeout));
        Assert.True(ex.CertificateRejected);
        Assert.True(ex.Pinned);
        await IgnoreErrors(server);
    }

    [Fact]
    public async Task Client_ConnectFailure_CarriesTheException()
    {
        int port = ClosedPort();
        var client = new IrcClient(Options(port, tls: false));
        ConnectionStateEventArgs? failed = null;
        client.StateChanged += (_, e) => { if (e.State == ConnectionState.Failed) failed = e; };
        await client.ConnectAsync().WaitAsync(Timeout);
        Assert.NotNull(failed);
        var socket = Assert.IsAssignableFrom<SocketException>(failed!.Error);
        Assert.Equal(SocketError.ConnectionRefused, socket.SocketErrorCode);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task Client_Abort_OnARealSocket_ReportsTheError()
    {
        await using var server = new FakeIrcServer();
        var client = new IrcClient(Options(server.Port, tls: false));
        var dropped = new TaskCompletionSource<ConnectionStateEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += (_, e) => { if (e.State == ConnectionState.Disconnected) dropped.TrySetResult(e); };
        await client.ConnectAsync();
        var peer = await server.AcceptAsync(Timeout);
        await peer.RegisterAsync();
        var error = new IrcRegistrationException(IrcRegistrationFailure.NoResponse, "silence");
        client.Abort(error);
        var e = await dropped.Task.WaitAsync(Timeout);
        Assert.Same(error, e.Error);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task Client_ServerSaysErrorAndCloses_KeepsTheText()
    {
        await using var server = new FakeIrcServer();
        var client = new IrcClient(Options(server.Port, tls: false));
        var dropped = new TaskCompletionSource<ConnectionStateEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += (_, e) => { if (e.State == ConnectionState.Disconnected) dropped.TrySetResult(e); };
        await client.ConnectAsync();
        var peer = await server.AcceptAsync(Timeout);
        await peer.SendAsync("ERROR :Closing Link: bye");
        peer.Drop();
        var e = await dropped.Task.WaitAsync(Timeout);
        // A clean close or a reset, depending on timing: either way the ERROR text is kept for the drop line.
        Assert.True(e.Error is null or IOException, e.Error?.ToString());
        Assert.NotNull(e.Detail);
        Assert.Equal("Closing Link: bye", client.LastServerError);
        await client.DisposeAsync();
    }

    private static int ClosedPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static X509Certificate2 MakeCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    // One TLS handshake with cert on loopback; the client is expected to abort it.
    private static (int Port, Task Server) TlsServer(X509Certificate2 cert)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var ssl = new SslStream(client.GetStream());
                await ssl.AuthenticateAsServerAsync(cert);
            }
            finally { listener.Stop(); }
        });
        return (port, server);
    }

    private static async Task IgnoreErrors(Task t)
    {
        try { await t.WaitAsync(Timeout); } catch { }
    }
}
