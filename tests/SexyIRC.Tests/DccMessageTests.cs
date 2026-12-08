using System.Net;
using SexyIRC.App.Model.Dcc;

namespace SexyIRC.Tests;

public class DccMessageTests
{
    [Fact] public void Send_QuotedName()
    {
        Assert.True(DccMessage.TryParse("SEND \"foto de bob.png\" 2130706433 5000 1234", out var r));
        Assert.Equal((DccType.Send, "foto de bob.png", IPAddress.Loopback, 5000, 1234L, (string?)null, false),
            (r.Type, r.FileName, r.Address, r.Port, r.Size, r.Token, r.IsPassive));
    }

    [Fact] public void Send_Passive_WithToken()
    {
        Assert.True(DccMessage.TryParse("SEND foto.png 2130706433 0 1234 77", out var r));
        Assert.Equal((DccType.Send, "foto.png", 0, 1234L, "77", true), (r.Type, r.FileName, r.Port, r.Size, r.Token, r.IsPassive));
    }

    [Fact] public void Send_Over4GB()
    {
        Assert.True(DccMessage.TryParse("SEND foto.png 3221225985 5000 5000000000", out var r));
        Assert.Equal(5_000_000_000L, r.Size);
    }

    [Fact] public void Send_IPv6AndExtraSpaces()
    {
        Assert.True(DccMessage.TryParse("  SEND  foto.png   2001:db8::1  5000  1234  ", out var r));
        Assert.Equal((IPAddress.Parse("2001:db8::1"), 5000, 1234L), (r.Address, r.Port, r.Size));
    }

    [Fact] public void Chat()
    {
        Assert.True(DccMessage.TryParse("CHAT chat 3221225985 5000", out var r));
        Assert.Equal((DccType.Chat, IPAddress.Parse("192.0.2.1"), 5000, (string?)null, false),
            (r.Type, r.Address, r.Port, r.Token, r.IsPassive));
    }

    [Fact] public void Chat_Passive_WithToken()
    {
        Assert.True(DccMessage.TryParse("CHAT chat 3221225985 0 12", out var r));
        Assert.Equal((DccType.Chat, true, "12"), (r.Type, r.IsPassive, r.Token));
    }

    [Theory]
    [InlineData("SEND foto.png x 5000 1234")]
    [InlineData("SEND foto.png 2130706433 70000 1234")]
    [InlineData("SEND foto.png 2130706433 0 1234")]      // pasivo sin token
    [InlineData("SEND foto.png 2130706433 5000 0")]
    [InlineData("SEND foto.png 2130706433 5000 -5")]
    [InlineData("SEND \"sin cierre 2130706433 5000 1")]
    [InlineData("SEND")]
    [InlineData("")]
    [InlineData("SEND foto.png 2130706433 5000")]                         // falta el tamaño
    [InlineData("SEND foto.png 2130706433 5000 1234 77 extra")]
    [InlineData("SEND foto.png 4294967296 5000 1234")]                    // IP fuera de uint32
    [InlineData("SEND foto.png 2130706433 -1 1234")]
    [InlineData("SEND foto.png 2130706433 99999999999999999999 1234")]    // puerto desbordado
    [InlineData("SEND foto.png 2130706433 5000 99999999999999999999")]    // tamaño desbordado
    [InlineData("SEND foto.png 2130706433 +5000 1234")]
    [InlineData("SEND \"\" 2130706433 5000 1234")]
    [InlineData("SEND \"a b\"x 2130706433 5000 1234")]
    [InlineData("CHAT chat 2130706433")]
    [InlineData("CHAT wboard 2130706433 5000")]
    [InlineData("CHAT chat 2130706433 0")]
    [InlineData("CHAT chat 2130706433 5000 12 extra")]
    public void Invalid(string args) => Assert.False(DccMessage.TryParse(args, out _));

    [Fact] public void Invalid_TooLongOrBadToken()
    {
        Assert.False(DccMessage.TryParse("SEND " + new string('a', 5000) + " 2130706433 5000 1234", out _));
        Assert.False(DccMessage.TryParse("SEND foto.png 2130706433 0 1234 " + new string('7', 100), out _));
        Assert.False(DccMessage.TryParse("SEND foto.png 2130706433 0 1234 7\u00017", out _));
    }

    [Theory][InlineData("RESUME foto.png 5000 0")][InlineData("ACCEPT foto.png 5000 0")][InlineData("XMIT x")]
    public void ResumeAcceptUnknown_AreIgnoredTypes(string args) => Assert.True(DccMessage.IsIgnoredType(args));

    [Theory][InlineData("SEND foto.png x 5000 1234")][InlineData("CHAT chat 2130706433 5000")][InlineData("send")]
    public void SendAndChat_AreNotIgnored(string args) => Assert.False(DccMessage.IsIgnoredType(args));

    [Fact] public void Format() =>
        Assert.Equal("SEND \"foto de bob.png\" 2130706433 0 1234 77",
            DccMessage.FormatSend("foto de bob.png", IPAddress.Loopback, 0, 1234, "77"));

    [Fact] public void Format_UnquotedAndChat()
    {
        Assert.Equal("SEND foto.png 3221225985 5000 1234", DccMessage.FormatSend("foto.png", IPAddress.Parse("192.0.2.1"), 5000, 1234, null));
        Assert.Equal("CHAT chat 3221225985 5000", DccMessage.FormatChat(IPAddress.Parse("192.0.2.1"), 5000, null));
        Assert.Equal("CHAT chat 2130706433 0 12", DccMessage.FormatChat(IPAddress.Loopback, 0, "12"));
    }

    [Fact] public void Format_RoundTrips()
    {
        Assert.True(DccMessage.TryParse(DccMessage.FormatSend("foto de bob.png", IPAddress.Loopback, 0, 5_000_000_000, "77"), out var r));
        Assert.Equal(("foto de bob.png", 5_000_000_000L, "77"), (r.FileName, r.Size, r.Token));
    }
}
