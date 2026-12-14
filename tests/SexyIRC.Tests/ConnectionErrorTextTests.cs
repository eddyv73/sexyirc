using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class ConnectionErrorTextTests
{
    private static readonly ConnectionContext Direct = new("irc.example.org", 6697, Tls: true, ViaBouncer: false);
    private static readonly ConnectionContext Plain = new("irc.example.org", 6667, Tls: false, ViaBouncer: false);
    private static readonly ConnectionContext Bouncer = new("bnc.example.org", 6697, Tls: true, ViaBouncer: true);

    private static string Text(Exception? e, ConnectionContext? ctx = null, string? detail = null, string? serverError = null) =>
        ConnectionErrorText.Describe(e, detail ?? e?.Message, ctx ?? Direct, serverError);

    [Theory]
    [InlineData(SocketError.HostNotFound, "no se encontró el servidor irc.example.org · revisa la dirección")]
    [InlineData(SocketError.NoData, "no se encontró el servidor irc.example.org · revisa la dirección")]
    [InlineData(SocketError.TryAgain, "no se pudo buscar irc.example.org · ¿tienes internet?")]
    [InlineData(SocketError.ConnectionRefused, "irc.example.org:6697 rechazó la conexión · revisa el puerto o si el servidor está encendido")]
    [InlineData(SocketError.TimedOut, "irc.example.org no responde · revisa la dirección, el puerto y tu conexión")]
    [InlineData(SocketError.NetworkUnreachable, "no hay ruta hasta irc.example.org · revisa tu conexión")]
    [InlineData(SocketError.HostUnreachable, "no hay ruta hasta irc.example.org · revisa tu conexión")]
    public void SocketErrors(SocketError code, string expected) =>
        Assert.Equal(expected, Text(new SocketException((int)code)));

    [Fact]
    public void SocketError_InsideAnIOException_IsFound() =>
        Assert.Equal("se cortó la conexión con el servidor",
            Text(new IOException("reset", new SocketException((int)SocketError.ConnectionReset))));

    [Fact]
    public void Unreachable_LanHost_OnMacOs_HintsTheLocalNetworkPermission()
    {
        var lan = new ConnectionContext("192.168.1.20", 6667, Tls: false, ViaBouncer: false);
        string text = Text(new SocketException((int)SocketError.HostUnreachable), lan);
        Assert.StartsWith("no hay ruta hasta 192.168.1.20", text);
        Assert.Equal(OperatingSystem.IsMacOS(), text.Contains("«Red local»"));
    }

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.5.5", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.9", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("homelab.local", true)]
    [InlineData("fd00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("irc.libera.chat", false)]
    public void IsLocalHost(string host, bool local) => Assert.Equal(local, ConnectionErrorText.IsLocalHost(host));

    [Fact]
    public void ConnectTimeout()
    {
        Assert.Equal("irc.example.org no responde · revisa la dirección, el puerto y tu conexión",
            Text(new ConnectTimeoutException(TimeSpan.FromSeconds(20), duringTls: false)));
        Assert.StartsWith("irc.example.org no completó TLS · ¿el puerto usa TLS?",
            Text(new ConnectTimeoutException(TimeSpan.FromSeconds(20), duringTls: true)));
    }

    [Fact]
    public void Tls_InvalidCertificate_PointsToTheSetting()
    {
        var e = new TlsFailureException(SslPolicyErrors.RemoteCertificateChainErrors, certificateSeen: true, pinned: false,
            new AuthenticationException("remote certificate is invalid"));
        Assert.Equal("certificado no válido (autofirmado, caducado o de una autoridad desconocida) · si confías en el servidor: ⋯ → editar → aceptar certificado no válido",
            Text(e));
        Assert.True(ConnectionErrorText.IsPermanent(e, Direct));
    }

    [Fact]
    public void Tls_PinnedBouncerCertificateChanged()
    {
        var e = new TlsFailureException(SslPolicyErrors.None, certificateSeen: true, pinned: true, new AuthenticationException("x"));
        Assert.Equal("el certificado del bouncer cambió · si lo esperabas: ⋯ → editar → [olvidar huella]", Text(e, Bouncer));
    }

    [Fact]
    public void Tls_NoCertificate_AsksWhetherThePortUsesTls()
    {
        var e = new TlsFailureException(SslPolicyErrors.None, certificateSeen: false, pinned: false, new AuthenticationException("frame"));
        Assert.StartsWith("falló el cifrado TLS con irc.example.org · ¿el puerto usa TLS?", Text(e));
        Assert.False(ConnectionErrorText.IsPermanent(e, Direct));
    }

    [Fact]
    public void ClosedByServer()
    {
        var registered = Plain with { Registered = true };
        Assert.Equal("el servidor cerró la conexión", Text(null, registered, ConnectionErrorText.ClosedByServer));
        Assert.Equal("el servidor cerró la conexión (Closing Link: flood)",
            Text(null, registered, ConnectionErrorText.ClosedByServer, "Closing Link: flood"));
        // Plain text cut before the welcome: maybe a TLS port.
        Assert.Contains("¿el puerto usa TLS?", Text(null, Plain, ConnectionErrorText.ClosedByServer));
        Assert.DoesNotContain("TLS", Text(null, Direct, ConnectionErrorText.ClosedByServer));
    }

    [Fact]
    public void ServerError_ThenReset_KeepsTheServerWords() =>
        Assert.Equal("el servidor cerró la conexión (Closing Link: bye)",
            Text(new IOException("reset", new SocketException((int)SocketError.ConnectionReset)), serverError: "Closing Link: bye"));

    [Theory]
    [InlineData("Invalid credentials")]
    [InlineData("Unknown network homelab")]
    public void Bouncer_CredentialErrors(string serverError)
    {
        Assert.Equal(ConnectionErrorText.BouncerCredentials, Text(null, Bouncer, ConnectionErrorText.ClosedByServer, serverError));
        Assert.True(ConnectionErrorText.IsPermanent(null, Bouncer, serverError));
        Assert.False(ConnectionErrorText.IsPermanent(null, Direct, serverError));
        Assert.Contains("usuario/red@cliente", ConnectionErrorText.BouncerCredentials);
    }

    [Fact]
    public void Registration()
    {
        var nick = new IrcRegistrationException(IrcRegistrationFailure.ErroneousNick, "Erroneous Nickname", "nová");
        Assert.Equal("nick no válido: nová (Erroneous Nickname) · cámbialo en ⋯ → editar", Text(nick));
        Assert.True(ConnectionErrorText.IsPermanent(nick, Direct));
        var timeout = new IrcRegistrationException(IrcRegistrationFailure.Timeout, "x");
        Assert.Equal("el servidor no completó el registro a tiempo", Text(timeout));
        Assert.Contains("¿el puerto usa TLS?", Text(timeout, Plain));
        Assert.False(ConnectionErrorText.IsPermanent(timeout, Direct));
        Assert.Equal("el servidor dejó de responder", Text(new IrcRegistrationException(IrcRegistrationFailure.NoResponse, "x")));
    }

    [Fact]
    public void Socks5_MessageIsAlreadySpanish() =>
        Assert.Equal("proxy socks5: x", Text(new Socks5Exception("proxy socks5: x")));

    [Fact]
    public void Unknown_KeepsTheDetail() =>
        Assert.Equal("se cortó la conexión (algo raro)", Text(new InvalidOperationException("algo raro")));

    [Fact]
    public void Sasl()
    {
        Assert.Contains("cuenta o contraseña incorrectas", ConnectionErrorText.Sasl(IrcProblem.SaslFailed, 904, viaBouncer: false));
        Assert.Equal(ConnectionErrorText.BouncerCredentials, ConnectionErrorText.Sasl(IrcProblem.SaslFailed, 904, viaBouncer: true));
        Assert.Contains("no ofrece SASL", ConnectionErrorText.Sasl(IrcProblem.SaslNotOffered, null, viaBouncer: false));
    }
}
