using SexyIRC.App.Presentation;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public sealed class SessionDccSendTests : IDisposable
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static readonly byte[] Data = [1, 2, 3, 4, 5];
    private const string Offered = "dcc: ofreciendo foto.png (5 B) a bob · [usar dcc activo] [cancelar]";
    private const string Confirm = "dcc: la otra persona verá tu dirección ip · [continuar] [cancelar]";
    private const string Usage = "Uso: /dcc send nick ruta | chat nick | list | close n | ip [dirección]";

    private readonly string _dir = Directory.CreateTempSubdirectory("sexyirc-dcc-send-").FullName;
    private readonly string _path;

    public SessionDccSendTests()
    {
        _path = Path.Combine(_dir, "foto.png");
        File.WriteAllBytes(_path, Data);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<SessionHarness> StartAsync(bool confirmed = true)
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(QueuedUi: true));
        h.Config.DccIp = "127.0.0.1";
        h.Config.DccIpConfirmed = confirmed;
        return h;
    }

    private static void Exec(SessionHarness h, string command, Buffer? where = null)
    {
        new CommandProcessor(h.Manager).Execute(where ?? h.Session.ServerBuffer, command);
        h.Pump();
    }

    private static void Feed(SessionHarness h, string line)
    {
        h.Receive(line);
        h.Pump();
    }

    private static BufferLine Last(SessionHarness h, string name = "bob") => h.Buffer(name).Lines[^1];

    private static Task<bool> LastIsAsync(SessionHarness h, string text, string name = "bob") =>
        h.PumpUntilAsync(() => h.Session.FindBuffer(name) is { Lines.Count: > 0 } b && b.Lines[^1].Text == text, Ten);

    private static int AllLines(SessionHarness h) => h.Session.Buffers.Sum(b => b.Lines.Count) + h.Session.ServerBuffer.Lines.Count;

    // The token at the end of our last passive offer.
    private static string Token(SessionHarness h) => Regex.Match(h.Sent[^1], " (\\d+)\u0001$").Groups[1].Value;

    private static int Port(Match m) => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);

    private static async Task<string?> ReadLineAsync(Stream s)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        using var cts = new CancellationTokenSource(Ten);
        while (true)
        {
            if (await s.ReadAsync(one, cts.Token) == 0) return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray());
            bytes.Add(one[0]);
        }
    }

    private static async Task WriteAsync(Stream s, string text) => await s.WriteAsync(Encoding.UTF8.GetBytes(text));

    private static async Task<byte[]> ReceiveAsync(Stream net, long size)
    {
        var got = new MemoryStream();
        await DccStreams.ReceiveFileAsync(net, got, size, _ => { }, TimeProvider.System, Ten, CancellationToken.None);
        return got.ToArray();
    }

    /// <summary>The other side of a DCC connection, listening on loopback for our one connection.</summary>
    private sealed class Peer : IDisposable
    {
        private readonly DccListener _listener = DccListener.Start(IPAddress.Loopback);
        public Peer() => Accepting = _listener.AcceptOneAsync(TimeProvider.System, Ten, CancellationToken.None);
        public int Port => _listener.Port;
        public Task<Socket> Accepting { get; }
        public Socket? Socket { get; private set; }
        public NetworkStream? Net { get; private set; }

        public async Task<NetworkStream> StreamAsync()
        {
            Socket = await Accepting.WaitAsync(Ten);
            return Net = new NetworkStream(Socket, ownsSocket: false);
        }

        public void Dispose()
        {
            _listener.Dispose();
            Net?.Dispose();
            Socket?.Dispose();
        }
    }

    // "/dcc chat bob", bob answers the passive request from a loopback listener: the "=bob" buffer is up.
    private static async Task<NetworkStream> OpenChatAsync(SessionHarness h, Peer peer)
    {
        Exec(h, "/dcc chat bob");
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 {peer.Port} {Token(h)}\u0001");
        var net = await peer.StreamAsync();
        Assert.True(await LastIsAsync(h, "dcc: chat directo con bob conectado", "=bob"));
        return net;
    }

    // ---- sending ------------------------------------------------------------

    [Fact]
    public async Task Send_OffersPassiveFirst()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
        var line = Last(h);
        Assert.Equal(Offered, line.Text);
        Assert.Equal((LineAction.DccActive, LineAction.DccCancel), (line.Action, line.Action2));
        var t = h.Session.DccTransfers.Single();
        Assert.Equal((DccKind.Send, false, true, DccState.Waiting), (t.Kind, t.Incoming, t.Passive, t.State));
    }

    [Fact]
    public async Task Send_HomePath_ResolvesAgainstTheHomeFolder()
    {
        using var h = await StartAsync();
        Directory.CreateDirectory(h.Dcc.HomeFolder);
        string inHome = Path.Combine(h.Dcc.HomeFolder, "foto.png");
        File.WriteAllBytes(inHome, Data);
        Exec(h, "/dcc send bob ~/foto.png");
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
        Assert.Equal(Path.GetFullPath(inHome), h.Session.DccTransfers.Single().LocalPath);
    }

    [Fact]
    public async Task Send_PathWithSpaces_IsQuoted()
    {
        using var h = await StartAsync();
        string spaced = Path.Combine(_dir, "mi foto.png");
        File.WriteAllBytes(spaced, Data);
        Exec(h, $"/dcc send bob {spaced}");
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND \"mi foto\\.png\" 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
    }

    [Fact]
    public async Task PassiveReply_ConnectsAndSendsTheFile()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 {peer.Port} 5 {Token(h)}\u0001");
        var receiving = ReceiveAsync(await peer.StreamAsync(), 5);
        Assert.True(await LastIsAsync(h, "dcc: foto.png enviado a bob (5 B)"), string.Join(" | ", h.Texts(h.Buffer("bob"))));
        Assert.Equal(Data, await receiving.WaitAsync(Ten));
        Assert.Equal(DccState.Done, h.Session.DccTransfers.Single().State);
    }

    [Fact]
    public async Task ReplyWithWrongToken_OrFromAnotherNick_IsIgnoredSilently()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        string token = Token(h);
        int lines = AllLines(h);
        using var peer = new Peer();
        Feed(h, $":carol!c@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 {peer.Port} 5 {token}\u0001");
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 {peer.Port} 5 1{token}\u0001");
        await Task.Delay(200);
        h.Pump();
        Assert.False(peer.Accepting.IsCompleted);
        Assert.Equal(lines, AllLines(h));
        Assert.Null(h.Session.FindBuffer("carol"));
        Assert.DoesNotContain(h.Session.Buffers.SelectMany(b => b.Lines), l => l.Action == LineAction.DccAccept);
        Assert.Equal(DccState.Waiting, h.Session.DccTransfers.Single().State);
    }

    [Fact]
    public async Task ActiveFallback_ListensAndAnnounces()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        h.Session.RunLineAction(LineAction.DccActive, Last(h).ActionId);
        var m = Regex.Match(h.Sent[^1], "^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 (\\d+) 5\u0001$");
        Assert.True(m.Success, h.Sent[^1]);
        Assert.Equal("dcc: esperando que bob acepte foto.png (dcc activo)", Last(h).Text);
        using var socket = await DccStreams.ConnectAsync(new IPEndPoint(IPAddress.Loopback, Port(m)), TimeProvider.System, Ten, CancellationToken.None);
        await using var net = new NetworkStream(socket, ownsSocket: false);
        Assert.Equal(Data, await ReceiveAsync(net, 5).WaitAsync(Ten));
        Assert.True(await LastIsAsync(h, "dcc: foto.png enviado a bob (5 B)"));
    }

    [Fact]
    public async Task ActiveFallback_TwiceIsNotAvailable_AndALatePassiveReplyIsIgnored()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        string token = Token(h);
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccActive, id);
        int sent = h.Sent.Count;
        h.Session.RunLineAction(LineAction.DccActive, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 {peer.Port} 5 {token}\u0001");
        await Task.Delay(200);
        Assert.False(peer.Accepting.IsCompleted);
        Assert.Equal(sent, h.Sent.Count);
    }

    [Fact]
    public async Task FirstSend_AsksForConfirmation_Once()
    {
        using var h = await StartAsync(confirmed: false);
        Exec(h, $"/dcc send bob {_path}");
        Assert.Empty(h.Sent);
        var line = Last(h);
        Assert.Equal(Confirm, line.Text);
        Assert.Equal((LineAction.DccContinue, LineAction.DccCancel), (line.Action, line.Action2));
        Assert.Equal(DccState.PendingConfirm, h.Session.DccTransfers.Single().State);

        h.Session.RunLineAction(LineAction.DccContinue, line.ActionId);
        Assert.True(h.Config.DccIpConfirmed);
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND foto\\.png 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
        Assert.Equal(Offered, Last(h).Text);

        Exec(h, $"/dcc send bob {_path}");
        Assert.Equal(2, h.Sent.Count);
        Assert.Equal(Offered, Last(h).Text);
        Assert.DoesNotContain(h.Session.DccTransfers, t => t.State == DccState.PendingConfirm);
    }

    [Fact]
    public async Task CancelOnTheConfirmLine_SendsNothing()
    {
        using var h = await StartAsync(confirmed: false);
        Exec(h, $"/dcc send bob {_path}");
        h.Session.RunLineAction(LineAction.DccCancel, Last(h).ActionId);
        Assert.Equal("dcc: cancelado", Last(h).Text);
        Assert.Empty(h.Sent);
        Assert.False(h.Config.DccIpConfirmed);
    }

    [Fact]
    public async Task PendingConfirm_ExpiresAfterFiveMinutes_AndCancelsSilentlyOnDisconnect()
    {
        using var h = await StartAsync(confirmed: false);
        Exec(h, $"/dcc send bob {_path}");
        var first = h.Session.DccTransfers.Single();
        h.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        h.Pump();
        Assert.Equal(DccState.Cancelled, first.State);
        Assert.Equal(Confirm, Last(h).Text);

        Exec(h, $"/dcc send bob {_path}");
        int id = Last(h).ActionId;
        var second = h.Session.DccTransfers.Single(t => t.Id == id);
        int lines = h.Buffer("bob").Lines.Count;
        await h.ReconnectAsync();
        h.Pump();
        Assert.Equal(DccState.Cancelled, second.State);
        Assert.Equal(lines, h.Buffer("bob").Lines.Count);

        h.Session.RunLineAction(LineAction.DccContinue, id);
        Assert.Equal("dcc: esa oferta ya no está disponible", Last(h).Text);
        Assert.DoesNotContain(h.Sent, s => s.Contains("DCC", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoAnswer_AfterFiveMinutes_Fails()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        h.Time.Advance(TimeSpan.FromMinutes(5));
        h.Pump();
        Assert.Equal("dcc: bob no respondió a foto.png", Last(h).Text);
        Assert.Equal(DccState.Failed, h.Session.DccTransfers.Single().State);
    }

    [Fact]
    public async Task Disconnect_CancelsTheWaitingPassiveSend()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        string token = Token(h);
        await h.ReconnectAsync();
        h.Pump();
        Assert.Equal("dcc: foto.png a bob cancelado al desconectar", Last(h).Text);
        Exec(h, "/dcc list");
        Assert.Equal("#1 enviar a bob · foto.png · 0 B de 5 B (0%) · cancelado", h.Session.ServerBuffer.Lines[^1].Text);

        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 {peer.Port} 5 {token}\u0001");
        await Task.Delay(200);
        Assert.False(peer.Accepting.IsCompleted);
    }

    [Fact]
    public async Task Disconnect_KeepsTheActiveListener()
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {_path}");
        h.Session.RunLineAction(LineAction.DccActive, Last(h).ActionId);
        var m = Regex.Match(h.Sent[^1], " (\\d+) 5\u0001$");
        await h.Session.DisconnectAsync();
        h.Pump();
        Assert.Equal(DccState.Waiting, h.Session.DccTransfers.Single().State);
        using var socket = await DccStreams.ConnectAsync(new IPEndPoint(IPAddress.Loopback, Port(m)), TimeProvider.System, Ten, CancellationToken.None);
        await using var net = new NetworkStream(socket, ownsSocket: false);
        Assert.Equal(Data, await ReceiveAsync(net, 5).WaitAsync(Ten));
        Assert.True(await LastIsAsync(h, "dcc: foto.png enviado a bob (5 B)"));
    }

    [Fact]
    public async Task SendAndChatFailures_HaveSpanishTexts()
    {
        using var h = await StartAsync();
        // A file big enough that the writes notice the peer is gone.
        string big = Path.Combine(_dir, "grande.bin");
        File.WriteAllBytes(big, new byte[8 * 1024 * 1024]);
        Exec(h, $"/dcc send bob {big}");
        using (var peer = new Peer())
        {
            Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC SEND grande.bin 2130706433 {peer.Port} 8388608 {Token(h)}\u0001");
            var net = await peer.StreamAsync();
            await ReadExactlyAsync(net, 1000);
            peer.Socket!.LingerState = new LingerOption(true, 0);   // reset, mid-file
            peer.Socket.Close();
            Assert.True(await h.PumpUntilAsync(() => Last(h).Text.StartsWith("dcc: falló grande.bin a bob: ", StringComparison.Ordinal), Ten),
                string.Join(" | ", h.Texts(h.Buffer("bob"))));
        }

        // An active chat nobody connects to.
        Exec(h, "/dcc chat bob");
        h.Session.RunLineAction(LineAction.DccActive, Last(h).ActionId);
        Assert.Matches("^PRIVMSG bob :\u0001DCC CHAT chat 2130706433 \\d+\u0001$", h.Sent[^1]);
        Assert.Equal("dcc: esperando que bob acepte el chat directo (dcc activo)", Last(h).Text);
        h.Time.Advance(TimeSpan.FromSeconds(120));
        Assert.True(await LastIsAsync(h, "dcc: falló el chat con bob: nadie se conectó en 120 s"), string.Join(" | ", h.Texts(h.Buffer("bob"))));
    }

    private static async Task ReadExactlyAsync(Stream s, int count)
    {
        using var cts = new CancellationTokenSource(Ten);
        await s.ReadExactlyAsync(new byte[count], cts.Token);
    }

    // ---- refusals -------------------------------------------------------------

    [Fact]
    public async Task ProxyNetwork_RefusesDcc()
    {
        using var h = await StartAsync();
        h.Session.Entry.UseProxy = true;
        h.Session.Entry.ProxyHost = "127.0.0.1";
        Exec(h, $"/dcc send bob {_path}");
        Assert.Equal("dcc está desactivado en esta red porque usa proxy socks5", Last(h).Text);
        h.Buffer("bob").Clear();
        Exec(h, "/dcc chat bob");
        Assert.Equal("dcc está desactivado en esta red porque usa proxy socks5", Last(h).Text);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Session.DccTransfers);
    }

    // The setting can change while connected: what counts is whether the live connection goes through the proxy.
    [Fact]
    public async Task ProxyOnTheLiveConnection_RefusesDcc_AfterTheSettingIsTurnedOff()
    {
        using var h = await StartAsync();
        h.Session.Entry.UseProxy = true;
        h.Session.Entry.ProxyHost = "127.0.0.1";
        await h.ReconnectAsync();
        h.Pump();
        Assert.Equal(SessionState.Connected, h.Session.State);
        h.Session.Entry.UseProxy = false;
        h.Sent.Clear();
        Exec(h, $"/dcc send bob {_path}");
        Assert.Equal("dcc está desactivado en esta red porque usa proxy socks5", Last(h).Text);
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        Assert.Equal("dcc: oferta de bob ignorada (dcc está desactivado en redes con proxy socks5)", Last(h).Text);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Theory]
    [InlineData("foto.png")]
    [InlineData("./foto.png")]
    public async Task RelativePath_IsRefused(string typed)
    {
        using var h = await StartAsync();
        Exec(h, $"/dcc send bob {typed}");
        Assert.Equal("dcc: usa una ruta completa (por ejemplo ~/foto.png)", Last(h).Text);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task MissingFile_And_Folder_AreRefused()
    {
        using var h = await StartAsync();
        string missing = Path.Combine(_dir, "nada.png");
        Exec(h, $"/dcc send bob {missing}");
        Assert.Equal($"dcc: no existe {missing}", Last(h).Text);
        Exec(h, $"/dcc send bob {_dir}");
        Assert.Equal($"dcc: {_dir} es una carpeta", Last(h).Text);
        string empty = Path.Combine(_dir, "vacio.png");
        File.WriteAllBytes(empty, []);
        Exec(h, $"/dcc send bob {empty}");
        Assert.Equal($"dcc: {empty} está vacío", Last(h).Text);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task Symlink_SendsItsTarget_AndALinkToAFolderIsAFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        using var h = await StartAsync();
        string link = Path.Combine(_dir, "enlace.png");
        File.CreateSymbolicLink(link, _path);
        Exec(h, $"/dcc send bob {link}");
        Assert.Matches("^PRIVMSG bob :\u0001DCC SEND enlace\\.png 2130706433 0 5 \\d+\u0001$", h.Sent[^1]);
        Assert.Equal(_path, h.Session.DccTransfers.Single().LocalPath);

        string folderLink = Path.Combine(_dir, "carpeta");
        Directory.CreateSymbolicLink(folderLink, _dir);
        Exec(h, $"/dcc send bob {folderLink}");
        Assert.Equal($"dcc: {folderLink} es una carpeta", Last(h).Text);
    }

    [Fact]
    public async Task NotConnected_SaysSo()
    {
        using var h = await StartAsync();
        await h.Session.DisconnectAsync();
        h.Pump();
        Exec(h, $"/dcc send bob {_path}");
        Assert.Equal(UiText.NotConnected, h.Session.ServerBuffer.Lines[^1].Text);
        Exec(h, "/dcc chat bob");
        Assert.Equal(UiText.NotConnected, h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Empty(h.Session.DccTransfers);
    }

    [Fact]
    public async Task BadArguments_ShowUsage()
    {
        using var h = await StartAsync();
        foreach (var cmd in new[] { "/dcc", "/dcc send bob", "/dcc chat", "/dcc close", "/dcc close x", "/dcc frob", "/dcc send #lobby /tmp/x",
                     "/dcc chat :bob", "/dcc chat =bob", $"/dcc chat {new string('b', 100)}" })
        {
            Exec(h, cmd);
            Assert.Equal(Usage, h.Session.ServerBuffer.Lines[^1].Text);
        }
        Assert.Empty(h.Sent);
    }

    // ---- incoming chat ----------------------------------------------------------

    [Fact]
    public async Task IncomingChat_Active_Accept_ConnectsAndOpensTheBuffer()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 {peer.Port}\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        var net = await peer.StreamAsync();
        Assert.True(await LastIsAsync(h, "dcc: chat directo con bob conectado", "=bob"));

        await WriteAsync(net, "hola nova\n");
        Assert.True(await LastIsAsync(h, "hola nova", "=bob"));
        h.Session.Send(h.Buffer("=bob"), "hola bob");
        Assert.Equal("hola bob", await ReadLineAsync(net));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task IncomingChat_Passive_Accept_ListensAndReplies()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 0 77\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        var m = Regex.Match(h.Sent[^1], "^PRIVMSG bob :\u0001DCC CHAT chat 2130706433 (\\d+) 77\u0001$");
        Assert.True(m.Success, h.Sent[^1]);
        using var socket = await DccStreams.ConnectAsync(new IPEndPoint(IPAddress.Loopback, Port(m)), TimeProvider.System, Ten, CancellationToken.None);
        Assert.True(await LastIsAsync(h, "dcc: chat directo con bob conectado", "=bob"));
        Assert.DoesNotContain("dcc: el chat directo llega en la próxima versión", h.Texts(h.Buffer("bob")));
    }

    [Fact]
    public async Task IncomingChat_Accept_AsksForIpConfirmationFirst()
    {
        using var h = await StartAsync(confirmed: false);
        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 {peer.Port}\u0001");
        int id = Last(h).ActionId;
        h.Session.RunLineAction(LineAction.DccAccept, id);
        Assert.Equal(Confirm, Last(h).Text);
        await Task.Delay(100);
        Assert.False(peer.Accepting.IsCompleted);
        h.Session.RunLineAction(LineAction.DccContinue, id);
        await peer.StreamAsync();
        Assert.True(await LastIsAsync(h, "dcc: chat directo con bob conectado", "=bob"));
    }

    [Fact]
    public async Task IncomingPassiveChat_NobodyConnects_Fails()
    {
        using var h = await StartAsync();
        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 0 77\u0001");
        h.Session.RunLineAction(LineAction.DccAccept, Last(h).ActionId);
        h.Time.Advance(TimeSpan.FromSeconds(120));
        Assert.True(await LastIsAsync(h, "dcc: falló el chat con bob: nadie se conectó en 120 s"));
        Assert.Null(h.Session.FindBuffer("=bob"));
    }

    // ---- direct chat --------------------------------------------------------------

    [Fact]
    public async Task Chat_OpensEqualsBuffer_LinesBothWays_NeverLogged()
    {
        using var h = await StartAsync();
        Exec(h, "/dcc chat bob");
        Assert.Matches("^PRIVMSG bob :\u0001DCC CHAT chat 2130706433 0 \\d+\u0001$", h.Sent[^1]);
        var request = Last(h);
        Assert.Equal("dcc: chat directo pedido a bob · [usar dcc activo] [cancelar]", request.Text);
        Assert.Equal((LineAction.DccActive, LineAction.DccCancel), (request.Action, request.Action2));

        using var peer = new Peer();
        Feed(h, $":bob!b@h PRIVMSG nova :\u0001DCC CHAT chat 2130706433 {peer.Port} {Token(h)}\u0001");
        var net = await peer.StreamAsync();
        Assert.True(await LastIsAsync(h, "dcc: chat directo con bob conectado", "=bob"));
        var chat = h.Buffer("=bob");
        Assert.True(chat.IsDccChat);
        Assert.False(ChatLog.IsLogged(chat));
        int sent = h.Sent.Count;

        h.Session.Send(chat, "hola bob");
        Assert.Equal("hola bob", await ReadLineAsync(net));
        Assert.Equal((LineKind.Message, "nova", "hola bob", true), (chat.Lines[^1].Kind, chat.Lines[^1].Nick, chat.Lines[^1].Text, chat.Lines[^1].IsSelf));

        await WriteAsync(net, "hola nova\n");
        Assert.True(await LastIsAsync(h, "hola nova", "=bob"));
        Assert.Equal((LineKind.Message, "bob", false), (chat.Lines[^1].Kind, chat.Lines[^1].Nick, chat.Lines[^1].IsSelf));

        Exec(h, "/me saluda", chat);
        Assert.Equal("\u0001ACTION saluda\u0001", await ReadLineAsync(net));
        Assert.Equal((LineKind.Action, "saluda"), (chat.Lines[^1].Kind, chat.Lines[^1].Text));

        await WriteAsync(net, "\u0001ACTION baila\u0001\n");
        Assert.True(await LastIsAsync(h, "baila", "=bob"));
        Assert.Equal((LineKind.Action, "bob"), (chat.Lines[^1].Kind, chat.Lines[^1].Nick));

        Assert.Equal(sent, h.Sent.Count);
    }

    [Fact]
    public async Task Chat_IncomingLines_LoseNulAndCr_AndLongLinesSaySo()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        await WriteAsync(net, "ho\0la\rx\r\n");
        Assert.True(await LastIsAsync(h, "holax", "=bob"), string.Join(" | ", h.Texts(h.Buffer("=bob"))));
        await WriteAsync(net, "\u0007a\u0001b\u001Bc\td\u0002e\u0002\n");
        Assert.True(await LastIsAsync(h, "abc\tde", "=bob"), string.Join(" | ", h.Texts(h.Buffer("=bob"))));
        Assert.Equal("abc\td\u0002e\u0002", h.Buffer("=bob").Lines[^1].Formatted);      // mIRC codes kept for the screen, as on IRC
        await WriteAsync(net, "\u0001ACTION\u0001\n");
        Assert.True(await h.PumpUntilAsync(() => h.Buffer("=bob").Lines[^1] is { Kind: LineKind.Action, Text: "" }, Ten));
        await WriteAsync(net, new string('a', 5000) + "\n");
        Assert.True(await LastIsAsync(h, "dcc: línea demasiado larga de bob; se cortó", "=bob"));
        Assert.Equal(new string('a', 4096), h.Buffer("=bob").Lines[^2].Text);
    }

    [Fact]
    public async Task Chat_ManyLongLines_GiveOneNoticePerWindow()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        string longLine = new string('a', 5000) + "\n";
        await WriteAsync(net, string.Concat(Enumerable.Repeat(longLine, 10)) + "fin\n");
        var chat = h.Buffer("=bob");
        Assert.True(await LastIsAsync(h, "fin", "=bob"));
        Assert.Equal(10, chat.Lines.Count(l => l.Text == new string('a', 4096)));
        Assert.Single(chat.Lines, l => l.Text == "dcc: línea demasiado larga de bob; se cortó");

        h.Time.Advance(TimeSpan.FromSeconds(5));                   // a new window tells again, once
        await WriteAsync(net, longLine + longLine + "fin2\n");
        Assert.True(await LastIsAsync(h, "fin2", "=bob"));
        Assert.Equal(2, chat.Lines.Count(l => l.Text == "dcc: línea demasiado larga de bob; se cortó"));
    }

    [Fact]
    public async Task Chat_Flood_IsCut_WithOneNotice()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        await WriteAsync(net, string.Concat(Enumerable.Range(0, 60).Select(i => $"linea {i}\n")) + "fin\n");
        var chat = h.Buffer("=bob");
        Assert.True(await h.PumpUntilAsync(() => chat.Lines.Any(l => l.Text == "dcc: demasiadas líneas de bob; se omitieron algunas"), Ten));
        await Task.Delay(200);
        h.Pump();
        Assert.Equal(20, chat.Lines.Count(l => l.Kind == LineKind.Message));
        Assert.Single(chat.Lines, l => l.Text.StartsWith("dcc: demasiadas", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Chat_WorksWhileIrcIsDown()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        await h.Session.DisconnectAsync();
        h.Pump();
        h.Session.Send(h.Buffer("=bob"), "sigo aquí");
        Assert.Equal("sigo aquí", await ReadLineAsync(net));
        Exec(h, "/me sigue", h.Buffer("=bob"));
        Assert.Equal("\u0001ACTION sigue\u0001", await ReadLineAsync(net));
        await WriteAsync(net, "yo también\n");
        Assert.True(await LastIsAsync(h, "yo también", "=bob"));
    }

    [Fact]
    public async Task ClosingTheChatBuffer_ClosesTheConnection()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        Assert.True(h.Session.CloseBuffer(h.Buffer("=bob")));
        Assert.Null(await ReadLineAsync(net));
        Assert.Equal(DccState.Cancelled, h.Session.DccTransfers.Single().State);
        h.Pump();
        Assert.Null(h.Session.FindBuffer("=bob"));
    }

    [Fact]
    public async Task ClosingTheChatBuffer_AlsoCancelsAWaitingChat()
    {
        using var h = await StartAsync();
        Exec(h, "/dcc chat bob");
        var t = h.Session.DccTransfers.Single();
        Assert.Equal(DccState.Waiting, t.State);
        Assert.True(h.Session.CloseBuffer(h.Session.OpenQuery("=bob")));
        Assert.Equal(DccState.Cancelled, t.State);
    }

    [Fact]
    public async Task Paste_IntoTheChat_GoesOnWhileIrcDrops()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        var p = new CommandProcessor(h.Manager);
        p.Paste(h.Buffer("=bob"), "uno\ndos\ntres");
        Assert.Equal("uno", await ReadLineAsync(net));
        await h.Session.DisconnectAsync();
        h.Pump();
        h.Time.Advance(PasteQueue.Interval);
        h.Pump();
        Assert.Equal("dos", await ReadLineAsync(net));
        h.Time.Advance(PasteQueue.Interval);
        h.Pump();
        Assert.Equal("tres", await ReadLineAsync(net));
    }

    [Fact]
    public async Task PeerClosingTheChat_SaysSo_AndSendingThenSaysNotConnected()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        await OpenChatAsync(h, peer);
        peer.Socket!.Shutdown(SocketShutdown.Both);
        Assert.True(await LastIsAsync(h, "dcc: bob cerró el chat directo", "=bob"));
        h.Session.Send(h.Buffer("=bob"), "¿sigues?");
        Assert.Equal("dcc: el chat directo con bob no está conectado", Last(h, "=bob").Text);
    }

    [Fact]
    public async Task DccClose_OfAChat_ShowsNothingMore()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        var net = await OpenChatAsync(h, peer);
        int id = h.Session.DccTransfers.Single().Id;
        Exec(h, $"/dcc close {id}");
        Assert.Equal($"dcc: #{id} cerrado", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Null(await ReadLineAsync(net));
        await Task.Delay(100);
        h.Pump();
        Assert.Equal("dcc: chat directo con bob conectado", Last(h, "=bob").Text);
    }

    // ---- /dcc list, close, ip -------------------------------------------------------

    [Fact]
    public async Task List_And_Close()
    {
        using var h = await StartAsync();
        Exec(h, "/dcc list");
        Assert.Equal("dcc: no hay transferencias", h.Session.ServerBuffer.Lines[^1].Text);

        Feed(h, ":bob!b@h PRIVMSG nova :\u0001DCC SEND foto.png 2130706433 5000 1234\u0001");
        Exec(h, $"/dcc send bob {_path}");
        Exec(h, "/dcc list");
        var server = h.Texts(h.Session.ServerBuffer);
        Assert.Equal(["#1 recibir de bob · foto.png · 0 B de 1.2 KB (0%) · ofrecido", "#2 enviar a bob · foto.png · 0 B de 5 B (0%) · esperando"],
            server.TakeLast(2));

        Exec(h, "/dcc close 2");
        Assert.Equal("dcc: #2 cerrado", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Equal(DccState.Cancelled, h.Session.DccTransfers.Single(t => t.Id == 2).State);
        Exec(h, "/dcc close 9");
        Assert.Equal("dcc: no hay #9", h.Session.ServerBuffer.Lines[^1].Text);
        Exec(h, "/dcc list");
        Assert.Equal("#2 enviar a bob · foto.png · 0 B de 5 B (0%) · cancelado", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task List_ShowsAChat()
    {
        using var h = await StartAsync();
        using var peer = new Peer();
        await OpenChatAsync(h, peer);
        Exec(h, "/dcc list");
        Assert.Equal("#1 chat con bob · conectado", h.Session.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task DccIp_Command_ShowsSetsAndClears()
    {
        using var h = await StartAsync();
        h.Config.DccIp = "";
        Exec(h, "/dcc ip");
        Assert.Equal("dcc: ip anunciada: automática", h.Session.ServerBuffer.Lines[^1].Text);
        Exec(h, "/dcc ip 192.0.2.9");
        Assert.Equal("dcc: ip anunciada: 192.0.2.9", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Equal("192.0.2.9", h.Config.DccIp);
        Assert.Equal("192.0.2.9", h.Manager.DccIp);
        Assert.Equal(1, h.Saves);
        Exec(h, "/dcc ip 127.0.0.1");
        Assert.Equal("dcc: dirección no válida", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Equal("192.0.2.9", h.Config.DccIp);
        Exec(h, "/dcc ip -");
        Assert.Equal("dcc: ip anunciada: automática", h.Session.ServerBuffer.Lines[^1].Text);
        Assert.Equal("", h.Config.DccIp);
    }
}
