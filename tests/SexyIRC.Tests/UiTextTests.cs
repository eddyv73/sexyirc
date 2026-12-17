using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class UiTextTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 0, 41, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, "⌘N")]
    [InlineData(false, "Alt+N")]
    public void Mod_UsesCommandSymbolOnMac(bool mac, string expected) => Assert.Equal(expected, UiText.Mod("N", mac));

    [Theory]
    [InlineData(true, "⌘⇧M")]
    [InlineData(false, "Alt+M")]
    public void NicksKey_PerPlatform(bool mac, string expected) => Assert.Equal(expected, UiText.NicksKey(mac));

    [Theory]
    [InlineData(1, true, "⌘1")]
    [InlineData(9, false, "Alt+9")]
    [InlineData(10, true, "")]
    [InlineData(0, true, "")]
    public void BufferKey_OnlyOneToNine(int n, bool mac, string expected) => Assert.Equal(expected, UiText.BufferKey(n, mac));

    [Fact]
    public void Branch_LastUsesCorner()
    {
        Assert.Equal("├─ ", UiText.Branch(false));
        Assert.Equal("└─ ", UiText.Branch(true));
    }

    [Fact]
    public void TreeName_StripsChannelHashAndMarksQueries()
    {
        Assert.Equal(("# ", "lobby"), UiText.TreeName(new Buffer("n", "#lobby", BufferKind.Channel)));
        Assert.Equal(("# ", "#weird"), UiText.TreeName(new Buffer("n", "##weird", BufferKind.Channel)));
        Assert.Equal(("@ ", "bob"), UiText.TreeName(new Buffer("n", "bob", BufferKind.Query)));
    }

    [Theory]
    [InlineData(SessionState.Connected, true, 3, "directo · 3")]
    [InlineData(SessionState.Connected, false, 3, "directo")]
    [InlineData(SessionState.Connected, true, 0, "directo")]
    [InlineData(SessionState.Connecting, false, 0, "conectando…")]
    [InlineData(SessionState.Failed, false, 0, "error")]
    [InlineData(SessionState.Disconnected, true, 2, "desconectado")]
    public void NetworkNote(SessionState state, bool collapsed, int buffers, string expected) =>
        Assert.Equal(expected, UiText.NetworkNote(state, collapsed, buffers));

    [Fact]
    public void NetworkListServer_SaysWhereItConnects()
    {
        Assert.Equal("irc.nova.net:6697", UiText.NetworkListServer(new NetworkEntry { Host = "irc.nova.net", Port = 6697 }));
        Assert.Equal("irc.nova.net:6697 · socks5",
            UiText.NetworkListServer(new NetworkEntry { Host = "irc.nova.net", Port = 6697, UseProxy = true }));
    }

    [Fact]
    public void Lag_FormatsKnownAndUnknown()
    {
        Assert.Equal("lag 12ms", UiText.Lag(TimeSpan.FromMilliseconds(12.4)));
        Assert.Equal("lag 7ms", UiText.Lag(TimeSpan.FromMilliseconds(7)));
        Assert.Equal("lag —", UiText.Lag(null));
    }

    [Fact]
    public void BufferTab_MarksActiveAndUnread()
    {
        var b = new Buffer("n", "#dev", BufferKind.Channel);
        Assert.Equal(("2:#dev", ""), UiText.BufferTab(2, b, active: false));
        b.Add(new BufferLine(T0, LineKind.Message, "bob", "hola", false, false, false));
        b.Add(new BufferLine(T0, LineKind.Message, "bob", "hola", false, false, false));
        Assert.Equal(("2:#dev", "+2"), UiText.BufferTab(2, b, active: false));
        Assert.Equal(("2:#dev", "*"), UiText.BufferTab(2, b, active: true));
    }

    [Fact]
    public void PromptWhere_NetworkAndBuffer()
    {
        Assert.Equal("@homelab:#lobby", UiText.PromptWhere(new Buffer("homelab", "#lobby", BufferKind.Channel) { IsJoined = true }));
        Assert.Equal("@homelab", UiText.PromptWhere(new Buffer("homelab", "homelab", BufferKind.Server)));
    }

    [Fact]
    public void HistoryTexts()
    {
        Assert.Equal("3 líneas de historial desde 00:41", UiText.HistoryDetail(3, T0));
        Assert.Equal("1 línea de historial", UiText.HistoryDetail(1, null));
        Assert.Equal("── 3 líneas de historial · ", UiText.HistoryCollapsed(3));
        Assert.Equal("── 1 línea de historial · ", UiText.HistoryCollapsed(1));
    }

    [Fact]
    public void NickCountAndClock()
    {
        Assert.Equal("nicks [4]", UiText.NickCount(4));
        Assert.Equal("00:41", UiText.Clock(T0));
    }

    [Fact]
    public void Transport_TlsOrPlain()
    {
        Assert.Equal("TLS · UTF-8", UiText.Transport(useTls: true));
        Assert.Equal("sin TLS · UTF-8", UiText.Transport(useTls: false));
    }

    [Fact]
    public void RemoveNetworkQuestion_NamesNetworkAndWarnsAboutPasswords() =>
        Assert.Equal("¿Eliminar la red homelab? Se borran su configuración y contraseñas guardadas.",
            UiText.RemoveNetworkQuestion("homelab"));

    [Fact]
    public void PaletteKind_And_Detail()
    {
        Assert.Equal(["canal", "privado", "red", "comando", "tema"],
            new[] { PaletteKind.Channel, PaletteKind.Query, PaletteKind.Network, PaletteKind.Command, PaletteKind.Theme }
                .Select(UiText.PaletteKind));
        Assert.Equal("(2 sin leer)", UiText.PaletteDetail(new PaletteItem(PaletteKind.Channel, "#dev · homelab", "2 sin leer", "", () => { })));
        Assert.Equal("", UiText.PaletteDetail(new PaletteItem(PaletteKind.Query, "bob · homelab", "", "", () => { })));
        Assert.Equal("conectada · desconectar",
            UiText.PaletteDetail(new PaletteItem(PaletteKind.Network, "homelab · directo", "conectada · desconectar", "", () => { })));
    }

    [Fact]
    public void UiText_Home()
    {
        Assert.Equal("~/nova", UiText.Home("nova", false));
        Assert.Equal("~/nova · ausente", UiText.Home("nova", true));
    }

    [Fact]
    public void UiText_Away()
    {
        Assert.Equal("ausente", UiText.Away(true));
        Assert.Equal("", UiText.Away(false));
    }
}
