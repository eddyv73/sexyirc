using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class ConnectCommandTests
{
    [Theory]
    [InlineData("irc.homelab.example", "irc.homelab.example", 6667, false, null, "")]
    [InlineData("irc.homelab.example -tls", "irc.homelab.example", 6697, true, null, "")]
    [InlineData("irc.homelab.example 7000 -tls -nick nova -join #lobby -join #dev", "irc.homelab.example", 7000, true, "nova", "#lobby,#dev")]
    [InlineData("-join #lobby,#dev irc.homelab.example", "irc.homelab.example", 6667, false, null, "#lobby,#dev")]
    public void Parses(string args, string host, int port, bool tls, string? nick, string join)
    {
        Assert.True(ConnectCommand.TryParse(args, out var r, out var error));
        Assert.Null(error);
        Assert.Equal((host, port, tls, nick, join), (r.Host, r.Port, r.Tls, r.Nick, string.Join(',', r.Join)));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("irc.homelab.example 70000", "puerto no válido: 70000")]
    [InlineData("irc.homelab.example 0", "puerto no válido: 0")]
    [InlineData("irc.homelab.example abc", "puerto no válido: abc")]
    [InlineData("irc.homelab.example -nick", "falta el valor de -nick")]
    [InlineData("irc.homelab.example -join", "falta el valor de -join")]
    [InlineData("irc.homelab.example -ssl", "opción desconocida: -ssl")]
    [InlineData("-tls", "falta el servidor")]
    [InlineData("irc.homelab.example -nick a,b", "nick no válido: a,b")]
    [InlineData("irc.homelab.example -join lobby", "canal no válido: lobby")]
    [InlineData("irc.homelab.example -join #a\rJOIN", "canal no válido: #a\rJOIN")]
    [InlineData("irc.homelab.example\r\nQUIT", "servidor no válido: irc.homelab.example\r\nQUIT")]
    [InlineData("irc.homelab.example 6667 extra", "sobra: extra")]
    public void Rejects(string args, string? error)
    {
        Assert.False(ConnectCommand.TryParse(args, out _, out var e));
        Assert.Equal(error, e);
    }
}
