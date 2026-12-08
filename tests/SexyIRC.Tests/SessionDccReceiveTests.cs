using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionDccReceiveTests
{
    private const string Offer = ":bob!b@h PRIVMSG nova :\u0001DCC SEND \"foto de bob.png\" 2130706433 5000 1234\u0001";
    private const string Done = "dcc: foto de bob.png recibido de bob (1.2 KB) · ";
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static readonly byte[] Data = Enumerable.Range(0, 1234).Select(i => (byte)(i * 7)).ToArray();

    private static async Task<SessionHarness> StartAsync(DccOptions? dcc = null)
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(QueuedUi: true, Dcc: dcc));
        h.Config.DccIp = "127.0.0.1";
        return h;
    }

    private static void Feed(SessionHarness h, string line)
    {
        h.Receive(line);
        h.Pump();
    }

    private static string OfferOn(int port) =>
        $":bob!b@h PRIVMSG nova :\u0001DCC SEND \"foto de bob.png\" 2130706433 {port} 1234\u0001";

    private static BufferLine Last(SessionHarness h, string nick = "bob") => h.Buffer(nick).Lines[^1];

    private static int ActionLines(SessionHarness h) =>
        h.Session.Buffers.Sum(b => b.Lines.Count(l => l is { Action: LineAction.DccAccept, Action2: LineAction.DccReject }));

    private static Task<bool> LastIsAsync(SessionHarness h, string prefix) =>
        h.PumpUntilAsync(() => h.Session.FindBuffer("bob")?.Lines[^1].Text.StartsWith(prefix, StringComparison.Ordinal) == true, Ten);

    /// <summary>A loopback DCC sender: listens, and on its one connection runs <paramref name="serve"/>.</summary>
    private sealed class Sender : IDisposable
    {
        private readonly DccListener _listener = DccListener.Start(IPAddress.Loopback);
        private readonly CancellationTokenSource _stop = new();
        public int Port => _listener.Port;
        public Task Serving { get; }
        public volatile bool Connected;

        public Sender(Func<NetworkStream, CancellationToken, Task> serve)
        {
            Serving = Task.Run(async () =>
            {
                using var socket = await _listener.AcceptOneAsync(TimeProvider.System, Ten, _stop.Token);
                Connected = true;
                await using var net = new NetworkStream(socket, ownsSocket: false);
                await serve(net, _stop.Token);
            });
        }

        public static Sender Whole() => new((net, ct) =>
            DccStreams.SendFileAsync(net, new MemoryStream(Data), Data.Length, _ => { }, TimeProvider.System, Ten, ct));

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
        }
    }

    private static async Task SendAllAsync(NetworkStream net, CancellationToken ct) =>
        await DccStreams.SendFileAsync(net, new MemoryStream(Data), Data.Length, _ => { }, TimeProvider.System, Ten, ct);

    // ---- offers -----------------------------------------------------------

    [Fact]
    public async Task Offer_ShowsAcceptReject_InBobsQuery_AndDoesNothingElse()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        var line = Last(h);
        Assert.Equal("dcc: bob ofrece foto de bob.png (1.2 KB) · [aceptar] [rechazar]", line.Text);
        Assert.Equal((LineAction.DccAccept, LineAction.DccReject), (line.Action, line.Action2));
        Assert.Equal(h.Session.DccTransfers.Single().Id, line.ActionId);
        Assert.Empty(h.Sent);
        Assert.False(Directory.Exists(h.Dcc.DownloadFolder));
        Assert.DoesNotContain("CTCP DCC de bob", h.Texts(h.Session.ServerBuffer));     // no pasa por CtcpResponder
    }

    [Fact]
    public async Task HistoryOffer_IsIgnored()
    {
        using var h = await StartAsync();
        h.Receive(":srv BATCH +h1 chathistory bob");
        h.Receive("@batch=h1 " + Offer);
        h.Receive(":srv BATCH -h1");
        h.Pump();
        Assert.Null(h.Session.FindBuffer("bob"));
        Assert.Empty(h.Sent);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task IgnoredSender_IsDropped()
    {
        using var h = await StartAsync();
        h.Session.AddIgnore("bob!*@*");
        Feed(h, Offer);
        Assert.Null(h.Session.FindBuffer("bob"));
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task OfferToAChannel_IsIgnored()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG #lobby :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        Assert.Null(h.Session.FindBuffer("bob"));
        Assert.Null(h.Session.FindBuffer("#lobby"));
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task OwnEcho_IsIgnored()
    {
        using var h = await StartAsync();
        // Addressed to our own nick, so only IsSelf can stop it.
        Feed(h, ":nova!u@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        Assert.Null(h.Session.FindBuffer("nova"));
        Assert.Empty(h.Session.DccTransfers);
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");   // the same from bob is an offer
        Assert.Single(h.Session.DccTransfers);
    }

    [Fact]
    public async Task ProxyNetwork_IgnoresTheOffer_WithALine()
    {
        using var h = await StartAsync();
        h.Session.Entry.UseProxy = true;
        h.Session.Entry.ProxyHost = "127.0.0.1";
        Feed(h, Offer);
        var line = Last(h);
        Assert.Equal("dcc: oferta de bob ignorada (dcc está desactivado en redes con proxy socks5)", line.Text);
        Assert.Equal(LineAction.None, line.Action);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task BadName_IsRefused()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND \"../../.ssh/authorized_keys\" 2130706433 5000 1234\u0001");
        var line = Last(h);
        Assert.Equal("dcc: bob ofreció un archivo con nombre no válido; se ignoró", line.Text);
        Assert.Equal((LineAction.None, LineAction.None), (line.Action, line.Action2));
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task LoopbackPeer_IsRefused_WhenNotAllowed()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { AllowLoopbackPeers = false });
        Feed(h, Offer);
        Assert.Equal("dcc: oferta no válida de bob", Last(h).Text);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task MappedLoopbackPeer_IsRefused()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { AllowLoopbackPeers = false });
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png ::ffff:127.0.0.1 5000 1234\u0001");
        Assert.Equal("dcc: oferta no válida de bob", Last(h).Text);
    }

    [Fact]
    public async Task LanPeer_IsOffered()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { AllowLoopbackPeers = false });
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 3232235796 5000 1234\u0001");
        Assert.Equal("dcc: bob ofrece foto.png (1.2 KB) · [aceptar] [rechazar]", Last(h).Text);
    }

    [Fact]
    public async Task OfferFromOneOfOurOwnAddresses_IsRefused()
    {
        var own = IPAddress.Parse("192.168.1.20");
        using var h = await StartAsync(SessionHarness.TestDcc() with { AllowLoopbackPeers = false, IsOwnAddress = ip => ip.Equals(own) });
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 3232235796 5000 1234\u0001");
        Assert.Equal("dcc: oferta no válida de bob", Last(h).Text);
    }

    [Fact]
    public async Task ResumeRequest_IsIgnoredSilently()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC RESUME foto.png 5000 0\u0001");
        Assert.Null(h.Session.FindBuffer("bob"));
        Assert.Empty(h.Sent);
        Assert.DoesNotContain("CTCP DCC de bob", h.Texts(h.Session.ServerBuffer));
    }

    [Fact]
    public async Task SixthPendingOffer_IsDropped()
    {
        using var h = await StartAsync();
        for (int i = 1; i <= 6; i++) Feed(h, $":user{i}!u@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        Assert.Equal(5, ActionLines(h));
        Assert.Null(h.Session.FindBuffer("user6"));
    }

    [Fact]
    public async Task ThirdOfferFromTheSameNick_IsDropped()
    {
        using var h = await StartAsync();
        for (int i = 0; i < 3; i++) Feed(h, Offer);
        Assert.Equal(2, ActionLines(h));
        Assert.Equal(2, h.Buffer("bob").Lines.Count);
    }

    [Fact]
    public async Task ExpiredOffers_DoNotCountTowardTheLimit()
    {
        using var h = await StartAsync();
        for (int i = 1; i <= 5; i++) Feed(h, $":user{i}!u@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        h.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Feed(h, Offer);
        Assert.Equal((LineAction.DccAccept, LineAction.DccReject), (Last(h).Action, Last(h).Action2));
    }

    [Fact]
    public async Task HugeOffer_IsRefused()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 214748364800\u0001");
        Assert.Equal("dcc: oferta no válida de bob", Last(h).Text);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task ReplyShapedOffer_WithoutAMatchingSend_IsIgnoredSilently()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234 77\u0001");
        Assert.Null(h.Session.FindBuffer("bob"));
        Assert.Empty(h.Session.DccTransfers);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task ChatOffer_ShowsAcceptReject()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 5000\u0001");
        var line = Last(h);
        Assert.Equal("dcc: bob quiere un chat directo · [aceptar] [rechazar]", line.Text);
        Assert.Equal((LineAction.DccAccept, LineAction.DccReject), (line.Action, line.Action2));
        Assert.Equal(DccKind.Chat, h.Session.DccTransfers.Single().Kind);
    }

    [Fact]
    public async Task FourthRefusalInAMinute_IsDropped_WithoutABuffer_ThenShownAgain()
    {
        using var h = await StartAsync();
        const string bad = ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 80 1234\u0001";   // port < 1024
        for (int i = 0; i < 3; i++) Feed(h, bad);
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND \"../x\" 2130706433 5000 1234\u0001");
        Assert.Equal(3, h.Buffer("bob").Lines.Count);
        Assert.All(h.Buffer("bob").Lines, l => Assert.Equal("dcc: oferta no válida de bob", l.Text));

        Feed(h, ":carol!c@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 80 1234\u0001");   // per nick
        Assert.Single(h.Buffer("carol").Lines);

        h.Session.Entry.UseProxy = true;
        h.Session.Entry.ProxyHost = "127.0.0.1";
        for (int i = 1; i <= 4; i++) Feed(h, $":user{i}!u@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 5000\u0001");
        for (int i = 0; i < 3; i++) Feed(h, ":user1!u@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 5000\u0001");
        Assert.Equal(3, h.Buffer("user1").Lines.Count);
        h.Session.Entry.UseProxy = false;

        h.Time.Advance(TimeSpan.FromMinutes(1));
        Feed(h, bad);
        Assert.Equal(4, h.Buffer("bob").Lines.Count);
    }

    [Fact]
    public async Task RefusalsOverTheLimit_DoNotOpenAQuery()
    {
        using var h = await StartAsync();
        for (int i = 0; i < 3; i++) Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 80 1234\u0001");
        h.Session.CloseBuffer(h.Buffer("bob"));
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 80 1234\u0001");
        Assert.Null(h.Session.FindBuffer("bob"));
    }

    [Fact]
    public async Task StrangersFileName_MakesNoLinks_InAnyDccLine()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = Sender.Whole();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND #evil.png 2130706433 {sender.Port} 1234\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.True(await LastIsAsync(h, "dcc: #evil.png recibido de bob"));

        // Refused: no space; rejected; failed (nobody listens there any more).
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND #evil.png 2130706433 5000 214748364800\u0001");
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND #evil.png 2130706433 5000 1234\u0001");
        h.Session.RunLineAction(LineAction.DccReject, Last(h).ActionId);
        int closed;
        using (var gone = DccListener.Start(IPAddress.Loopback)) closed = gone.Port;
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND #evil.png 2130706433 {closed} 1234\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.True(await LastIsAsync(h, "dcc: falló #evil.png de bob"), string.Join(" | ", h.Texts(h.Buffer("bob"))));

        var texts = h.Texts(h.Buffer("bob"));
        Assert.Contains("dcc: recibiendo #evil.png de bob…", texts);
        Assert.Contains("dcc: rechazaste #evil.png de bob", texts);
        Assert.Contains("dcc: oferta no válida de bob", texts);
        foreach (var l in h.Buffer("bob").Lines)
        {
            var links = LinkFinder.ForLine(l);
            if (l.Action == LineAction.None) Assert.Empty(links);
            else Assert.All(links, x => Assert.Equal(LinkKind.Action, x.Kind));
        }
    }

    [Fact]
    public async Task NoSpaceLine_HasNoLinks()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { FreeSpace = _ => 10 });
        h.Config.DccIpConfirmed = true;
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND #evil.png 2130706433 5000 1234\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.Equal("dcc: no hay espacio para #evil.png (1.2 KB)", Last(h).Text);
        Assert.Empty(LinkFinder.ForLine(Last(h)));
    }

    // ---- accepting --------------------------------------------------------

    [Fact]
    public async Task ConfirmLine_IsShownOncePerTransfer()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccAccept, id);
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Single(h.Buffer("bob").Lines, l => l.Action == LineAction.DccContinue);
    }

    [Fact]
    public async Task Accept_FirstTime_AsksOnce_ThenSavesTheFile()
    {
        using var h = await StartAsync();
        using var sender = Sender.Whole();
        Feed(h, OfferOn(sender.Port));
        int id = Last(h).ActionId;

        h.Session.RunLineAction(LineAction.DccAccept, id);
        var confirm = Last(h);
        Assert.Equal("dcc: la otra persona verá tu dirección ip · [continuar] [cancelar]", confirm.Text);
        Assert.Equal((LineAction.DccContinue, LineAction.DccCancel, id), (confirm.Action, confirm.Action2, confirm.ActionId));
        await Task.Delay(50);
        Assert.False(sender.Connected);
        Assert.False(Directory.Exists(h.Dcc.DownloadFolder));

        h.Session.RunLineAction(LineAction.DccContinue, id);
        Assert.True(h.Config.DccIpConfirmed);
        Assert.Equal(1, h.Saves);
        Assert.True(await LastIsAsync(h, Done), string.Join(" | ", h.Texts(h.Buffer("bob"))));

        string path = Path.Combine(h.Dcc.DownloadFolder, "foto de bob.png");
        Assert.Equal(Done + path, Last(h).Text);
        Assert.Contains("dcc: recibiendo foto de bob.png de bob…", h.Texts(h.Buffer("bob")));
        Assert.Equal(Data, File.ReadAllBytes(path));
        var t = h.Session.DccTransfers.Single();
        Assert.Equal((DccState.Done, 1234L, path), (t.State, t.Bytes, t.LocalPath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(h.Dcc.DownloadFolder));
        }
        await sender.Serving.WaitAsync(Ten);
    }

    [Fact]
    public async Task Accept_AfterTheConfirmation_DoesNotAskAgain()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = Sender.Whole();
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.Equal("dcc: recibiendo foto de bob.png de bob…", Last(h).Text);
        Assert.True(await LastIsAsync(h, Done));
        Assert.Equal(0, h.Saves);
    }

    [Fact]
    public async Task Cancel_OnTheConfirmLine_DropsTheOffer()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccAccept, id);
        h.Session.RunLineAction(LineAction.DccCancel, id);
        Assert.Equal("dcc: cancelado", Last(h).Text);
        Assert.False(h.Config.DccIpConfirmed);
        h.Session.RunLineAction(LineAction.DccContinue, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
        Assert.Equal(0, h.Saves);
    }

    [Fact]
    public async Task Accept_ExistingName_GetsSuffix()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        Directory.CreateDirectory(h.Dcc.DownloadFolder);
        string old = Path.Combine(h.Dcc.DownloadFolder, "foto de bob.png");
        File.WriteAllText(old, "viejo");
        using var sender = Sender.Whole();
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.True(await LastIsAsync(h, Done));
        string fresh = Path.Combine(h.Dcc.DownloadFolder, "foto de bob (1).png");
        Assert.Equal(Done + fresh, Last(h).Text);
        Assert.Equal(Data, File.ReadAllBytes(fresh));
        Assert.Equal("viejo", File.ReadAllText(old));
    }

    [Fact]
    public async Task Accept_NoSpace_Refuses()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { FreeSpace = _ => 10 });
        h.Config.DccIpConfirmed = true;
        Feed(h, Offer);
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.Equal("dcc: no hay espacio para foto de bob.png (1.2 KB)", Last(h).Text);
        Assert.False(Directory.Exists(h.Dcc.DownloadFolder));
    }

    [Fact]
    public async Task Accept_UnknownFreeSpace_Proceeds()
    {
        using var h = await StartAsync(SessionHarness.TestDcc() with { FreeSpace = _ => null });
        h.Config.DccIpConfirmed = true;
        using var sender = Sender.Whole();
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.True(await LastIsAsync(h, Done));
        Assert.Equal(Data, File.ReadAllBytes(Path.Combine(h.Dcc.DownloadFolder, "foto de bob.png")));
    }

    [Fact]
    public async Task Accept_PeerClosesEarly_DeletesThePartialFile()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = new Sender(async (net, ct) =>
        {
            await net.WriteAsync(Data.AsMemory(0, 500), ct);
            // Wait for the ack of all 500 bytes so they are not lost to a reset, then hang up.
            var ack = new byte[4];
            uint got = 0;
            while (got < 500)
            {
                await net.ReadExactlyAsync(ack, ct);
                got = (uint)ack[0] << 24 | (uint)ack[1] << 16 | (uint)ack[2] << 8 | ack[3];
            }
        });
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.True(await LastIsAsync(h, "dcc: falló"), string.Join(" | ", h.Texts(h.Buffer("bob"))));
        Assert.Equal("dcc: falló foto de bob.png de bob: incompleta: 500 B de 1.2 KB", Last(h).Text);
        Assert.Empty(Directory.GetFiles(h.Dcc.DownloadFolder));
        Assert.Equal(DccState.Failed, h.Session.DccTransfers.Single().State);
    }

    [Fact]
    public async Task Reject_SendsNothing_AndTheActionsExpire()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccReject, id);
        Assert.Equal("dcc: rechazaste foto de bob.png de bob", Last(h).Text);
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task UnknownId_IsNotAvailable()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        h.Session.RunLineAction(LineAction.DccAccept, 999);
        Assert.Equal("dcc: esa oferta ya no está disponible", h.Session.ActiveOrServer().Lines[^1].Text);
    }

    [Fact]
    public async Task PassiveOffer_Accept_ListensAndReplies()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 0 1234 77\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);

        var m = Regex.Match(h.Sent[^1], "^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 (\\d+) 1234 77\u0001$");
        Assert.True(m.Success, h.Sent[^1]);
        int port = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        using (var socket = await DccStreams.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), TimeProvider.System, Ten, CancellationToken.None))
        await using (var net = new NetworkStream(socket, ownsSocket: false))
        {
            var sending = SendAllAsync(net, CancellationToken.None);
            Assert.True(await LastIsAsync(h, "dcc: foto.png recibido de bob (1.2 KB) · "), string.Join(" | ", h.Texts(h.Buffer("bob"))));
            await sending.WaitAsync(Ten);
        }
        Assert.Equal(Data, File.ReadAllBytes(Path.Combine(h.Dcc.DownloadFolder, "foto.png")));
    }

    [Fact]
    public async Task PassiveOffer_WithoutAnAddress_SaysSo()
    {
        using var h = await StartAsync();
        h.Config.DccIp = "";
        h.Config.DccIpConfirmed = true;
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 0 1234 77\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        Assert.Equal("dcc: no sé qué ip anunciar · usa /dcc ip dirección", Last(h).Text);
        Assert.Empty(h.Sent);
    }

    // ---- lifetime ---------------------------------------------------------

    [Fact]
    public async Task Disconnect_ExpiresPendingOffers()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        await h.ReconnectAsync();
        h.Pump();
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
        Assert.Equal(DccState.Cancelled, h.Session.DccTransfers.Single().State);
    }

    [Fact]
    public async Task Drop_ExpiresPendingOffers()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        h.Client.SimulateDisconnect("conexión perdida");
        h.Pump();
        Assert.NotEqual(SessionState.Connected, h.Session.State);
        Assert.Equal(DccState.Cancelled, h.Session.DccTransfers.Single().State);
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
    }

    [Fact]
    public async Task Offer_ExpiresAfterFiveMinutes()
    {
        using var h = await StartAsync();
        Feed(h, Offer);
        int id = Last(h).ActionId;
        h.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
    }

    [Fact]
    public async Task RemovingTheNetwork_CancelsRunningTransfers()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = new Sender(async (net, ct) =>
        {
            // Sends nothing and waits for the receiver to go away.
            var buffer = new byte[16];
            try { while (await net.ReadAsync(buffer, ct) > 0) { } }
            catch (IOException) { }
        });
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        var t = h.Session.DccTransfers.Single();
        Assert.True(await h.PumpUntilAsync(() => t.State == DccState.Running, Ten));
        string path = t.LocalPath!;
        Assert.True(File.Exists(path));

        await h.Manager.RemoveNetworkAsync(h.Session);
        h.Pump();
        Assert.True(t.Cancel.IsCancellationRequested);
        Assert.Equal(DccState.Cancelled, t.State);
        Assert.True(await h.PumpUntilAsync(() => !File.Exists(path), Ten));
        await sender.Serving.WaitAsync(Ten);
        h.Pump();
        Assert.DoesNotContain(h.Texts(h.Buffer("bob")), l => l.StartsWith("dcc: falló", StringComparison.Ordinal));
        Assert.Empty(h.Errors);
    }

    // The app closing does not wait for the transfer's own cleanup on the pool: the partial file goes at once.
    [Fact]
    public async Task ClosingTheApp_DeletesThePartialFile_AtOnce()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = new Sender(async (net, ct) =>
        {
            var buffer = new byte[16];
            try { while (await net.ReadAsync(buffer, ct) > 0) { } }
            catch (IOException) { }
        });
        Feed(h, OfferOn(sender.Port));
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        var t = h.Session.DccTransfers.Single();
        Assert.True(await h.PumpUntilAsync(() => t.State == DccState.Running, Ten));
        string path = t.LocalPath!;
        Assert.True(File.Exists(path));

        h.Session.CloseDcc();
        Assert.False(File.Exists(path));
        Assert.Equal(DccState.Cancelled, t.State);
        await sender.Serving.WaitAsync(Ten);
    }

    [Fact]
    public async Task UserCancel_OfARunningTransfer_SaysCancelado()
    {
        using var h = await StartAsync();
        h.Config.DccIpConfirmed = true;
        using var sender = new Sender(async (net, ct) =>
        {
            var buffer = new byte[16];
            try { while (await net.ReadAsync(buffer, ct) > 0) { } }
            catch (IOException) { }
        });
        Feed(h, OfferOn(sender.Port));
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccAccept, id);
        var t = h.Session.DccTransfers.Single();
        Assert.True(await h.PumpUntilAsync(() => t.State == DccState.Running, Ten));
        string path = t.LocalPath!;
        h.Session.RunLineAction(LineAction.DccCancel, id);
        Assert.Equal("dcc: cancelado", Last(h).Text);
        Assert.True(await h.PumpUntilAsync(() => !File.Exists(path), Ten));
        await sender.Serving.WaitAsync(Ten);
        h.Pump();
        Assert.Equal("dcc: cancelado", Last(h).Text);
    }
}
