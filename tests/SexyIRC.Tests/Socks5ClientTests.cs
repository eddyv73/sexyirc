using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class Socks5ClientTests
{
    private static readonly TimeSpan Timeout5 = TimeSpan.FromSeconds(5);

    private static async Task<string> FailAsync(FakeSocks5Server fake, string host = "irc.homelab.example",
        string? user = null, string? password = null)
    {
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port, user, password), host, 6697, Timeout5, default));
        return ex.Message;
    }

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task NoAuth_SendsTheNameToTheProxy_AndTunnels()
    {
        await using var fake = new FakeSocks5Server(new());
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "homelab.onion", 6697, Timeout5, default);
        Assert.Equal([0x00], fake.Methods);
        Assert.Equal((byte)0x03, fake.AddressType);
        Assert.Equal(("homelab.onion", 6697), (fake.RequestedHost, fake.RequestedPort));
        var tunnel = await fake.Tunnel;
        await tunnel.WriteAsync("PING :x\r\n"u8.ToArray());
        var buf = new byte[9];
        await tcp.GetStream().ReadExactlyAsync(buf);
        Assert.Equal("PING :x\r\n", Encoding.ASCII.GetString(buf));
    }

    [Fact]
    public async Task IpLiteral_UsesIPv4AddressType()
    {
        await using var fake = new FakeSocks5Server(new());
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "192.0.2.7", 6667, Timeout5, default);
        Assert.Equal((byte)0x01, fake.AddressType);
        Assert.Equal(("192.0.2.7", 6667), (fake.RequestedHost, fake.RequestedPort));
    }

    [Fact]
    public async Task IPv6Literal_UsesIPv6AddressType()
    {
        await using var fake = new FakeSocks5Server(new());
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "::1", 6667, Timeout5, default);
        Assert.Equal((byte)0x04, fake.AddressType);
        Assert.Equal("::1", fake.RequestedHost);
    }

    [Fact]
    public async Task UserPassword_UsesRfc1929()
    {
        await using var fake = new FakeSocks5Server(new(Method: 0x02));
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port, "nova", "pw"), "irc.homelab.example", 6697, Timeout5, default);
        Assert.Equal([0x00, 0x02], fake.Methods);
        Assert.Equal(("nova", "pw"), (fake.User, fake.Password));
        Assert.Equal("irc.homelab.example", fake.RequestedHost);
        await fake.Tunnel;
    }

    [Fact]
    public async Task WrongPassword_Fails()
    {
        await using var fake = new FakeSocks5Server(new(Method: 0x02, AcceptLogin: false));
        Assert.Equal("proxy socks5: usuario o contraseña rechazados", await FailAsync(fake, user: "nova", password: "bad"));
    }

    [Fact]
    public async Task ProxyWantsLogin_WithoutUser_Fails()
    {
        await using var fake = new FakeSocks5Server(new(Method: 0x02));
        Assert.Equal("proxy socks5: el proxy pide usuario y contraseña", await FailAsync(fake));
    }

    [Fact]
    public async Task NoAcceptableMethod_Fails()
    {
        await using var fake = new FakeSocks5Server(new(Method: 0xFF));
        Assert.Equal("proxy socks5: el proxy no acepta ningún método de autenticación ofrecido", await FailAsync(fake));
    }

    [Fact]
    public async Task NotSocks5_Fails()
    {
        await using var fake = new FakeSocks5Server(new(RawGreetingReply: [0x04, 0x00]));
        Assert.Equal("proxy socks5: la respuesta no es socks5", await FailAsync(fake));
    }

    [Fact]
    public async Task ReplyWithDomainBoundAddress_IsConsumedEntirely()
    {
        await using var fake = new FakeSocks5Server(new(BoundAddressType: 0x03));
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "irc.homelab.example", 6697, Timeout5, default);
        var tunnel = await fake.Tunnel;
        await tunnel.WriteAsync("hola"u8.ToArray());
        var buf = new byte[4];
        await tcp.GetStream().ReadExactlyAsync(buf);
        Assert.Equal("hola", Encoding.ASCII.GetString(buf));
    }

    [Fact]
    public async Task SilentProxy_TimesOut()
    {
        await using var fake = new FakeSocks5Server(new(Silent: true));
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "irc.homelab.example", 6697, TimeSpan.FromMilliseconds(300), default));
        Assert.Equal("proxy socks5: el proxy no respondió a tiempo", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task CallerCancellation_IsNotATimeout()
    {
        await using var fake = new FakeSocks5Server(new(Silent: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "irc.homelab.example", 6697, Timeout5, cts.Token));
    }

    [Fact]
    public async Task ClosedMidHandshake_Fails()
    {
        await using var fake = new FakeSocks5Server(new(CloseAfterGreeting: true));
        Assert.Equal("proxy socks5: el proxy cerró la conexión", await FailAsync(fake));
    }

    [Fact]
    public async Task TruncatedReply_IsTheClosedMessage()
    {
        // One byte of the two-byte method reply and then EOF.
        await using var fake = new FakeSocks5Server(new(RawGreetingReply: [0x05]));
        Assert.Equal("proxy socks5: el proxy cerró la conexión", await FailAsync(fake));
    }

    [Fact]
    public async Task ResetMidHandshake_IsTheSpanishClosedMessage()
    {
        // The fake waits for the client's login before an abortive close, so the client sees a reset.
        await using var fake = new FakeSocks5Server(new(Method: 0x02, CloseAfterGreeting: true));
        var ex = await Assert.ThrowsAnyAsync<IOException>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port, "nova", "pw"), "irc.homelab.example", 6697, Timeout5, default));
        Assert.IsType<Socks5Exception>(ex);
        Assert.Equal("proxy socks5: el proxy cerró la conexión", ex.Message);
    }

    [Fact]
    public async Task HostTooLong_FailsBeforeConnecting()
    {
        // A closed port: reaching the network would give the "no se pudo conectar" text instead.
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", ClosedPort()), new string('a', 256) + ".example", 6697, Timeout5, default));
        Assert.Equal("proxy socks5: el nombre del servidor es demasiado largo", ex.Message);
    }

    [Fact]
    public async Task LabelTooLong_FailsBeforeConnecting()
    {
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", ClosedPort()), new string('a', 64) + ".example", 6697, Timeout5, default));
        Assert.Equal("proxy socks5: el nombre del servidor es demasiado largo", ex.Message);
    }

    [Fact]
    public async Task InvalidName_FailsBeforeConnecting()
    {
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", ClosedPort()), "irc..homelab.example", 6697, Timeout5, default));
        Assert.Equal("proxy socks5: el nombre del servidor no es válido", ex.Message);
    }

    [Fact]
    public async Task UserTooLong_FailsBeforeConnecting()
    {
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", ClosedPort(), new string('n', 256), "pw"), "irc.homelab.example", 6697, Timeout5, default));
        Assert.Equal("proxy socks5: usuario o contraseña demasiado largos", ex.Message);
    }

    [Fact]
    public async Task NumericHost_IsAName_NotAnIPv4()
    {
        await using var fake = new FakeSocks5Server(new());
        using var tcp = await Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "123", 6697, Timeout5, default);
        Assert.Equal((byte)0x03, fake.AddressType);
        Assert.Equal("123", fake.RequestedHost);
    }

    [Theory]
    [InlineData(0x09, 0x00, 0x01, false, "proxy socks5: respuesta no válida del proxy")]
    [InlineData(0x01, 0x01, 0x01, false, "proxy socks5: respuesta no válida del proxy")]
    [InlineData(0x01, 0x00, 0x02, true, "proxy socks5: respuesta de autenticación no válida")]
    public async Task BadReplyFields_AreRefused(byte boundType, byte rsv, byte authVersion, bool withUser, string message)
    {
        await using var fake = new FakeSocks5Server(new(
            Method: (byte)(withUser ? 0x02 : 0x00), BoundAddressType: boundType, Rsv: rsv, AuthReplyVersion: authVersion));
        Assert.Equal(message, await FailAsync(fake, user: withUser ? "nova" : null, password: withUser ? "pw" : null));
    }

    [Fact]
    public async Task ClosedPort_FailsWithProxyMessage()
    {
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", ClosedPort()), "irc.homelab.example", 6697, Timeout5, default));
        Assert.StartsWith("proxy socks5: no se pudo conectar con el proxy (", ex.Message);
    }

    [Theory]
    [InlineData(0x01, "proxy socks5: fallo general del proxy")]
    [InlineData(0x05, "proxy socks5: conexión rechazada")]
    [InlineData(0x08, "proxy socks5: tipo de dirección no soportado")]
    [InlineData(0x09, "proxy socks5: respuesta desconocida (0x09)")]
    public async Task ReplyCode_HasSpanishMessage(byte code, string message)
    {
        await using var fake = new FakeSocks5Server(new(Reply: code));
        var ex = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new("127.0.0.1", fake.Port), "irc.homelab.example", 6697, TimeSpan.FromSeconds(5), default));
        Assert.Equal(message, ex.Message);
    }

    [Theory]
    [InlineData(0x02, "proxy socks5: conexión no permitida por el proxy")]
    [InlineData(0x03, "proxy socks5: red inalcanzable")]
    [InlineData(0x04, "proxy socks5: servidor inalcanzable")]
    [InlineData(0x06, "proxy socks5: tiempo de vida agotado")]
    [InlineData(0x07, "proxy socks5: comando no soportado")]
    [InlineData(0xAB, "proxy socks5: respuesta desconocida (0xAB)")]
    public void ReplyMessage_CoversTheTable(byte code, string message) =>
        Assert.Equal(message, Socks5Client.ReplyMessage(code));
}
