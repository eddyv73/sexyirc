using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Tests.Support;
using Xunit;

namespace SexyIRC.Tests;

/// <summary>
/// The Mac App Store build has no incoming-connection entitlement (<see cref="DccOptions.CanListen"/> false): DCC never
/// opens a listening port, sends stay passive and passive offers are explained instead of accepted.
/// </summary>
public sealed class SessionDccNoListenTests : IDisposable
{
    private const string NoListen = "dcc: esta versión no puede abrir puertos para dcc pasivo · pide a bob que lo envíe en modo normal (activo)";
    private readonly string _dir = Directory.CreateTempSubdirectory("sexyirc-dcc-nolisten-").FullName;
    private readonly string _path;

    public SessionDccNoListenTests()
    {
        _path = Path.Combine(_dir, "foto.png");
        File.WriteAllBytes(_path, [1, 2, 3, 4, 5]);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<SessionHarness> StartAsync()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(Dcc: SessionHarness.TestDcc() with { CanListen = false }));
        h.Config.DccIp = "127.0.0.1";
        h.Config.DccIpConfirmed = true;
        return h;
    }

    private static BufferLine Last(SessionHarness h) => h.Buffer("bob").Lines[^1];

    [Fact]
    public void Default_ListensOutsideTheSandbox() => Assert.True(new DccOptions { DownloadFolder = "x" }.CanListen);

    [Fact]
    public async Task Send_StaysPassive_WithoutTheActiveButton()
    {
        using var h = await StartAsync();
        new CommandProcessor(h.Manager).Execute(h.Session.ServerBuffer, $"/dcc send bob {_path}");
        h.Pump();
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
        var line = Last(h);
        Assert.Equal("dcc: ofreciendo foto.png (5 B) a bob · [cancelar]", line.Text);
        Assert.Equal((LineAction.DccCancel, LineAction.None), (line.Action, line.Action2));
    }

    [Fact]
    public async Task PassiveFileOffer_IsExplained_AndNothingIsSent()
    {
        using var h = await StartAsync();
        h.Receive(":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 0 1234 77\u0001");
        h.Pump();
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        h.Pump();
        Assert.Equal(NoListen, Last(h).Text);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task PassiveChatOffer_IsExplained_AndNothingIsSent()
    {
        using var h = await StartAsync();
        h.Receive(":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 0 77\u0001");
        h.Pump();
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        h.Pump();
        Assert.Equal(NoListen, Last(h).Text);
        Assert.Empty(h.Sent);
    }
}
