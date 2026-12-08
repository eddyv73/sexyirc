using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class NickMenuTests
{
    private static NickMenuEntry Find(IReadOnlyList<NickMenuEntry> menu, string header) =>
        menu.SelectMany(e => e.Children is null ? [e] : e.Children.Prepend(e)).First(e => e.Header == header);

    [Fact]
    public void Other_OffersQueryWhoisCtcpAndIgnore()
    {
        var menu = NickMenu.For(new NickRow("", "bob", "", IsSelf: false, IsOp: false, IsVoice: false), iAmOp: false);
        Assert.Equal("bob", menu[0].Header);
        Assert.False(menu[0].IsEnabled);
        Assert.True(Find(menu, "abrir privado").OpenQuery);
        Assert.Equal("/whois bob", Find(menu, "whois").Command);
        Assert.True(Find(menu, "copiar nick").CopyNick);
        Assert.Equal("/ctcp bob VERSION", Find(menu, "versión").Command);
        Assert.Equal("/ignore bob", Find(menu, "ignorar").Command);
    }

    [Fact]
    public void OperatorSubmenu_GreyedUnlessOp_AndFollowsTheirModes()
    {
        var plain = new NickRow("", "bob", "", IsSelf: false, IsOp: false, IsVoice: false);
        Assert.False(Find(NickMenu.For(plain, iAmOp: false), "operador").IsEnabled);

        var menu = NickMenu.For(plain, iAmOp: true);
        Assert.True(Find(menu, "operador").IsEnabled);
        Assert.Equal("/op bob", Find(menu, "dar op").Command);
        Assert.Equal("/voice bob", Find(menu, "dar voz").Command);
        Assert.Equal("/kick bob", Find(menu, "echar").Command);
        Assert.Equal("/ban bob", Find(menu, "banear").Command);
        Assert.Equal("/kickban bob", Find(menu, "banear y echar").Command);

        var opped = NickMenu.For(new NickRow("@", "bob", "", IsSelf: false, IsOp: true, IsVoice: true), iAmOp: true);
        Assert.Equal("/deop bob", Find(opped, "quitar op").Command);
        Assert.Equal("/devoice bob", Find(opped, "quitar voz").Command);
    }

    [Fact]
    public void Self_OnlyWhoisAndCopy()
    {
        var menu = NickMenu.For(new NickRow("@", "yo", "tú", IsSelf: true, IsOp: true, IsVoice: false), iAmOp: true);
        Assert.Equal(["yo (tú)", null, "whois", "copiar nick"], menu.Select(e => e.Header));
    }
}
