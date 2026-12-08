using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class WhoisCollectorTests
{
    private static IrcMessage P(string line) => IrcMessageParser.Parse(line);

    [Fact]
    public void FullBlock_EndsAt318()
    {
        var c = new WhoisCollector();
        Assert.Null(c.Add(P(":srv 311 nova bob b host.example * :Bob Real")));
        Assert.Null(c.Add(P(":srv 312 nova bob irc.homelab.example :homelab")));
        Assert.Null(c.Add(P(":srv 319 nova bob :@#lobby #dev")));
        Assert.Null(c.Add(P(":srv 330 nova bob bobacct :is logged in as")));
        Assert.Null(c.Add(P(":srv 671 nova bob :is using a secure connection")));
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"));
        Assert.NotNull(block);
        Assert.Equal("bob", block.Nick);
        Assert.Equal("bob · b@host.example · Bob Real", block.Lines[0]);
        Assert.Equal("servidor: irc.homelab.example (homelab)", block.Lines[1]);
        Assert.Equal("canales: @#lobby #dev", block.Lines[2]);
        Assert.Contains("cuenta: bobacct", block.Lines);
        Assert.Contains("conexión segura (TLS)", block.Lines);
    }

    [Theory]
    [InlineData(30, "inactivo: 30 s · conectado desde ")]
    [InlineData(300, "inactivo: 5 min · conectado desde ")]
    [InlineData(3900, "inactivo: 1 h 5 min · conectado desde ")]
    public void Idle_Format(int secs, string prefix)
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Bob Real"));
        c.Add(P($":srv 317 nova bob {secs} 1700000000 :seconds idle, signon time"));
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"))!;
        Assert.StartsWith(prefix, block.Lines[1]);
    }

    [Fact]
    public void Away301_OutsideWhois_IsSingleLine()
    {
        var c = new WhoisCollector();
        var block = c.Add(P(":srv 301 nova bob :comiendo"));
        Assert.Equal("bob", block!.Nick);
        Assert.Equal(["bob está ausente: comiendo"], block.Lines);
    }

    [Fact]
    public void Away301_InsideWhois_IsPartOfBlock()
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Bob Real"));
        Assert.Null(c.Add(P(":srv 301 nova bob :comiendo")));
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"))!;
        Assert.Contains("ausente: comiendo", block.Lines);
    }

    [Fact]
    public void Rpl318_WithoutData_IsSingleLine()
    {
        var c = new WhoisCollector();
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"));
        Assert.Equal("bob", block!.Nick);
        Assert.Equal(["whois de bob: sin datos"], block.Lines);
    }

    [Fact]
    public void OtherLines_AreTranslated()
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Bob Real"));
        c.Add(P(":srv 313 nova bob :is an IRC operator"));
        c.Add(P(":srv 307 nova bob :is a registered nick"));
        c.Add(P(":srv 338 nova bob 192.0.2.1 :actually using host"));
        c.Add(P(":srv 378 nova bob :is connecting from x"));
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"))!;
        Assert.Contains("operador de IRC", block.Lines);
        Assert.Contains("nick registrado", block.Lines);
        Assert.Contains("host real: 192.0.2.1", block.Lines);
        Assert.Contains("is connecting from x", block.Lines);
    }

    [Fact]
    public void IsWhois_Codes()
    {
        foreach (int code in new[] { 301, 307, 311, 312, 313, 317, 318, 319, 320, 330, 338, 378, 379, 671, 276 })
            Assert.True(WhoisCollector.IsWhois(code));
        Assert.False(WhoisCollector.IsWhois(251));
    }

    [Fact]
    public void Rpl311_StartsFreshBlock()
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Old"));
        c.Add(P(":srv 311 nova bob b host.example * :New"));
        var block = c.Add(P(":srv 318 nova bob :End of /WHOIS list"))!;
        Assert.Equal(["bob · b@host.example · New"], block.Lines);
    }

    [Fact]
    public void Clear_DropsUnfinishedWhois()
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Bob Real")); // no 318
        c.Clear();
        Assert.Equal(["bob está ausente: comiendo"], c.Add(P(":srv 301 nova bob :comiendo"))!.Lines);
    }

    [Fact]
    public void Idle_HugeSignon_OmitsSince()
    {
        var c = new WhoisCollector();
        c.Add(P(":srv 311 nova bob b host.example * :Bob Real"));
        c.Add(P(":srv 317 nova bob 5 99999999999999 :seconds idle, signon time"));
        Assert.Equal("inactivo: 5 s", c.Add(P(":srv 318 nova bob :End of /WHOIS list"))!.Lines[1]);
    }
}
