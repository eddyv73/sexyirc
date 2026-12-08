using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class OperatorCommandTests
{
    private static readonly string[] Host = [":bob!b@bob.example PRIVMSG #dev :hola"];

    private static async Task<(SessionHarness H, CommandProcessor P, SexyIRC.App.Model.Buffer Dev)> SetupAsync(params string[] incoming)
    {
        var h = await SessionHarness.ConnectedAsync("#dev");
        var dev = h.Buffer("#dev");
        h.Manager.Active = dev;
        foreach (var l in incoming) h.Receive(l);
        h.Sent.Clear();
        return (h, new CommandProcessor(h.Manager), dev);
    }

    [Fact]
    public async Task Op_SeveralNicks()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/op bob carol");
        Assert.Equal(["MODE #dev +oo bob carol"], h.Sent);
    }

    [Fact]
    public async Task Devoice_ChunksByModes()
    {
        var (h, p, dev) = await SetupAsync(":srv 005 nova MODES=2 :are supported");
        p.Execute(dev, "/devoice a b c");
        Assert.Equal(["MODE #dev -vv a b", "MODE #dev -v c"], h.Sent);
    }

    [Fact]
    public async Task Kick_WithReason()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/kick bob spam");
        Assert.Equal(["KICK #dev bob :spam"], h.Sent);
    }

    [Fact]
    public async Task Ban_KnownHost_UsesStarMask()
    {
        var (h, p, dev) = await SetupAsync(Host);
        p.Execute(dev, "/ban bob");
        Assert.Equal(["MODE #dev +b *!*@bob.example"], h.Sent);
    }

    [Fact]
    public async Task Ban_UnknownHost_AsksUserhost()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        Assert.Equal(["USERHOST carol"], h.Sent);
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.Equal(["USERHOST carol", "MODE #dev +b *!*@c.example"], h.Sent);
    }

    [Fact]
    public async Task Ban_UnknownNick_EmptyUserhost_Explains()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        h.Receive(":srv 302 nova :");
        Assert.Equal(["USERHOST carol"], h.Sent);
        Assert.Contains("carol: no existe ese nick", h.Texts(dev));
    }

    [Fact]
    public async Task Userhost_WithoutPending_GoesToServerBuffer()
    {
        var (h, _, dev) = await SetupAsync();
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.DoesNotContain(h.Sent, s => s.StartsWith("MODE", StringComparison.Ordinal));
        Assert.Contains(h.Texts(h.Session.ServerBuffer), t => t.Contains("carol"));
    }

    [Fact]
    public async Task Ban_Mask_AsIs()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban *!*@x");
        Assert.Equal(["MODE #dev +b *!*@x"], h.Sent);
    }

    [Fact]
    public async Task Kickban_BanThenKick()
    {
        var (h, p, dev) = await SetupAsync(Host);
        p.Execute(dev, "/kickban bob fuera");
        Assert.Equal(["MODE #dev +b *!*@bob.example", "KICK #dev bob :fuera"], h.Sent);
    }

    [Fact]
    public async Task Kickban_UnknownHost_KicksAfterBan()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/kickban carol fuera");
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.Equal(["USERHOST carol", "MODE #dev +b *!*@c.example", "KICK #dev carol :fuera"], h.Sent);
    }

    [Fact]
    public async Task Kickban_WithoutReason_KicksWithoutReason()
    {
        var (h, p, dev) = await SetupAsync(Host);
        p.Execute(dev, "/kickban bob");
        Assert.Equal(["MODE #dev +b *!*@bob.example", "KICK #dev bob"], h.Sent);
    }

    [Fact]
    public async Task Ban_NoUsage_ShowsUsage()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban");
        Assert.Contains("Uso: /ban nick|máscara", h.Texts(dev));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Unban()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/unban *!*@x");
        Assert.Equal(["MODE #dev -b *!*@x"], h.Sent);
    }

    [Fact]
    public async Task Invite_DefaultsToActiveChannel()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/invite bob");
        p.Execute(dev, "/invite carol #otro");
        Assert.Equal(["INVITE bob #dev", "INVITE carol #otro"], h.Sent);
    }

    [Fact]
    public async Task Mode_Forms()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/mode");
        p.Execute(dev, "/mode +nt");
        p.Execute(dev, "/mode nova +i");
        p.Execute(dev, "/mode #otro +i");
        Assert.Equal(["MODE #dev", "MODE #dev +nt", "MODE nova +i", "MODE #otro +i"], h.Sent);
    }

    [Fact]
    public async Task OperatorCommand_OutsideChannel_Explains()
    {
        var (h, p, _) = await SetupAsync();
        var server = h.Session.ServerBuffer;
        p.Execute(server, "/op bob");
        Assert.Contains("/op solo funciona en un canal", h.Texts(server));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Reconnect_DropsPendingBan()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        await h.ReconnectAsync();
        h.Sent.Clear();
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.DoesNotContain(h.Sent, s => s.StartsWith("MODE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Kick_ReasonWithSpaces_KeptWhole()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/kick bob a b c");
        Assert.Equal(["KICK #dev bob :a b c"], h.Sent);
    }

    [Fact]
    public async Task Kick_PastedNewline_DoesNotInjectSecondLine()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/kick bob x\r\nQUIT :bye");
        Assert.Equal(["KICK #dev bob :x"], h.Sent);
    }

    [Fact]
    public async Task Ban_ReplyAfterLifetime_DoesNothing()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        h.Time.Advance(TimeSpan.FromSeconds(16));
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.Equal(["USERHOST carol"], h.Sent);
    }

    [Fact]
    public async Task Ban_TwoInFlight_AnsweredInReverse_EachGetsItsHost()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        p.Execute(dev, "/ban dave");
        h.Receive(":srv 302 nova :dave=+d@d.example");
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.Equal(["USERHOST carol", "USERHOST dave", "MODE #dev +b *!*@d.example", "MODE #dev +b *!*@c.example"], h.Sent);
    }

    [Fact]
    public async Task Userhost_ForOtherNick_KeepsPendingEntry()
    {
        var (h, p, dev) = await SetupAsync();
        p.Execute(dev, "/ban carol");
        h.Receive(":srv 302 nova :erin=+e@e.example");
        h.Receive(":srv 302 nova :carol=+c@c.example");
        Assert.Equal(["USERHOST carol", "MODE #dev +b *!*@c.example"], h.Sent);
    }
}
