using System.Net.Sockets;
using System.Security.Authentication;
using SexyIRC.App;

namespace SexyIRC.Tests;

public class FingerprintDialogTests
{
    [Theory]
    [InlineData(SocketError.HostNotFound, "no se encuentra pi.lan")]
    [InlineData(SocketError.ConnectionRefused, "pi.lan:6697 rechazó la conexión")]
    [InlineData(SocketError.TimedOut, "pi.lan:6697 no responde")]
    [InlineData(SocketError.NetworkUnreachable, "no hay ruta hasta pi.lan")]
    public void ProbeErrorText_SocketErrors_ByCause(SocketError code, string start)
    {
        string text = FingerprintDialog.ProbeErrorText(new SocketException((int)code), "pi.lan", 6697);
        Assert.StartsWith(start, text);
        Assert.EndsWith(FingerprintDialog.RunningHint, text);
    }

    [Fact]
    public void ProbeErrorText_Timeout_IsNoAnswer()
    {
        string text = FingerprintDialog.ProbeErrorText(new TaskCanceledException(), "pi.lan", 6697);
        Assert.StartsWith("pi.lan:6697 no responde", text);
    }

    [Fact]
    public void ProbeErrorText_TlsFailure_SaysTls()
    {
        var ex = new AuthenticationException("handshake", new IOException("reset"));
        Assert.StartsWith("falló el tls con pi.lan:6697", FingerprintDialog.ProbeErrorText(ex, "pi.lan", 6697));
        Assert.StartsWith("falló el tls", FingerprintDialog.ProbeErrorText(new IOException("eof"), "pi.lan", 6697));
    }

    [Fact]
    public void ProbeErrorText_Other_IsGenericSpanish_WithoutTheRawMessage()
    {
        string text = FingerprintDialog.ProbeErrorText(new InvalidOperationException("Server presented no certificate."), "pi.lan", 6697);
        Assert.Equal($"no se pudo contactar con el bouncer en pi.lan:6697 · {FingerprintDialog.RunningHint}", text);
    }

    [Fact]
    public void WhereToCompare_NamesTheBouncerCommands()
    {
        Assert.Contains("sexyirc-bouncer fingerprint", FingerprintDialog.WhereToCompare);
        Assert.Contains("journalctl -u sexyirc-bouncer", FingerprintDialog.WhereToCompare);
    }
}
