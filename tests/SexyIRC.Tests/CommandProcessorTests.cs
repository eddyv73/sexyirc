using SexyIRC.App.Presentation;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class CommandProcessorTests
{
    private readonly ManualTimeProvider time = new();
    private readonly List<string> sent = [];
    private IrcClient? client;

    private async Task<(SessionManager M, NetworkSession S, CommandProcessor P)> Setup(bool connect = true)
    {
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks = [new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" }],
        };
        var m = new SessionManager(config, o =>
        {
            client = new IrcClient(o, sent.Add, time);
            return client;
        }, a => a(), time, _ => { });
        var s = m.Sessions[0];
        if (connect)
        {
            await m.ConnectAsync(s);
            client!.Receive(":srv 001 nova :Welcome");
            client.Receive(":nova!u@h JOIN #dev");
            sent.Clear();
        }
        return (m, s, new CommandProcessor(m));
    }

    private static Buffer Chan(NetworkSession s, string name) => s.Buffers.Single(b => b.Name == name);

    [Fact]
    public async Task Execute_PlainText_SendsPrivmsgToActive()
    {
        var (_, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "hola mundo");
        Assert.Contains("PRIVMSG #dev :hola mundo", sent);
    }

    [Fact]
    public async Task Execute_Join_Part_Nick_Msg_Me()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");

        p.Execute(dev, "/join #nuevo");
        p.Execute(dev, "/part");
        p.Execute(dev, "/part #otro");
        p.Execute(dev, "/nick karlita");
        p.Execute(dev, "/msg bob hola bob");
        p.Execute(dev, "/me saluda");
        p.Execute(dev, "/raw WHOIS bob");
        p.Execute(dev, "/topic nuevo tema");
        p.Execute(dev, "/quit adiós");

        Assert.Contains("JOIN #nuevo", sent);
        Assert.Contains("PART #dev", sent);
        Assert.Contains("PART #otro", sent);
        Assert.Contains("NICK karlita", sent);
        Assert.Contains("PRIVMSG bob :hola bob", sent);
        Assert.Contains("PRIVMSG #dev :\u0001ACTION saluda\u0001", sent);
        Assert.Contains("WHOIS bob", sent);
        Assert.Contains("TOPIC #dev :nuevo tema", sent);
        Assert.Contains(sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Contains(s.Buffers, b => b.Name == "bob" && b.Kind == BufferKind.Query);
    }

    [Fact]
    public async Task Execute_Query_OpensBufferAndActivates()
    {
        var (m, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "/query bob");
        var bob = s.Buffers.Single(b => b.Name == "bob");
        Assert.Same(bob, m.Active);
    }

    [Fact]
    public async Task Execute_Unknown_WritesSystemLine()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/frobnicate");
        var line = dev.Lines.Last();
        Assert.Equal(LineKind.System, line.Kind);
        Assert.Contains("/frobnicate", line.Text);
    }

    [Fact]
    public async Task Execute_Help_WritesSystemLines()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/help");
        Assert.Equal(LineKind.System, dev.Lines.Last().Kind);
        Assert.StartsWith("otros:", dev.Lines[^2].Text);
        Assert.Equal(UiText.SupportLine, dev.Lines.Last().Text);
        Assert.Contains(dev.Lines, l => l.Text == CommandCatalog.FirstSteps);
    }

    [Fact]
    public async Task Join_WithoutArgs_ShowsUsageWithKey()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/join");
        Assert.Equal("Uso: /join #canal [clave]", dev.Lines.Last().Text);
    }

    [Fact]
    public async Task Help_ForOneCommand()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/help kick");
        Assert.Equal("/kick nick [motivo] — echar del canal", dev.Lines.Last().Text);
    }

    [Fact]
    public async Task MsgToChannel_ShowsInChannelBuffer_NeverQuery()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(s.ServerBuffer, "/msg #dev hola");
        Assert.Contains("PRIVMSG #dev :hola", sent);
        Assert.DoesNotContain(s.Buffers, b => b.Kind == BufferKind.Query);
        Assert.Equal("hola", dev.Lines.Last().Text);
    }

    [Fact]
    public async Task Say_SendsSlashText()
    {
        var (_, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "/say /join es un comando");
        Assert.Contains("PRIVMSG #dev :/join es un comando", sent);
    }

    [Fact]
    public async Task Say_InServerBuffer_Explains()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/say hola");
        Assert.Equal("/say solo funciona en un canal o privado", s.ServerBuffer.Lines.Last().Text);
    }

    [Fact]
    public async Task Notice_And_Ctcp()
    {
        var (m, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        m.Active = dev;
        p.Execute(dev, "/notice bob hola");
        p.Execute(dev, "/ctcp bob version");
        Assert.Contains("NOTICE bob :hola", sent);
        Assert.Contains("PRIVMSG bob :\u0001VERSION\u0001", sent);
        Assert.Equal("CTCP VERSION enviado a bob", dev.Lines.Last().Text);
    }

    [Fact]
    public async Task Ctcp_PingWithoutArgs_UsesUnixMilliseconds()
    {
        var (_, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "/ctcp bob ping");
        Assert.Contains(sent, l => System.Text.RegularExpressions.Regex.IsMatch(l, "^PRIVMSG bob :\u0001PING \\d+\u0001$"));
    }

    [Fact]
    public async Task Whois_SendsWhois()
    {
        var (_, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "/whois bob");
        Assert.Contains("WHOIS bob", sent);
    }

    [Fact]
    public async Task Names_ListsNicksInActive()
    {
        var (m, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        m.Active = dev;
        p.Execute(dev, "/names");
        Assert.Contains("NAMES #dev", sent);
        client!.Receive(":srv 353 nova = #dev :@alice bob");
        client.Receive(":srv 366 nova #dev :End of /NAMES list.");
        Assert.Equal("nicks en #dev (2): @alice bob", dev.Lines.Last().Text);
    }

    [Fact]
    public async Task Close_Query_RemovesBuffer()
    {
        var (_, s, p) = await Setup();
        var bob = s.OpenQuery("bob");
        p.Execute(bob, "/close");
        Assert.DoesNotContain(s.Buffers, b => b.Name == "bob");
        Assert.DoesNotContain(sent, l => l.StartsWith("PART", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Close_ActiveChannel_PartsAndMovesActive()
    {
        var (m, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        m.Active = dev;
        p.Execute(dev, "/close");
        Assert.Contains("PART #dev", sent);
        Assert.Same(s.ServerBuffer, m.Active);
        Assert.Empty(s.Buffers);
        client!.Receive(":nova!u@h PART #dev");
        Assert.Empty(s.Buffers);
    }

    [Fact]
    public async Task Close_ActiveBuffer_MovesToPreviousOfSameNetwork()
    {
        var (m, s, p) = await Setup();
        var bob = s.OpenQuery("bob");
        m.Active = bob;
        p.Execute(bob, "/close");
        Assert.Same(Chan(s, "#dev"), m.Active);
    }

    [Fact]
    public async Task Close_ServerBuffer_IsRefused()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/close");
        Assert.Equal(LineKind.System, s.ServerBuffer.Lines.Last().Kind);
        Assert.Equal("el buffer del servidor no se cierra", s.ServerBuffer.Lines.Last().Text);
    }

    [Fact]
    public async Task Clear_EmptiesBuffer()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "hola");
        Assert.NotEmpty(dev.Lines);
        p.Execute(dev, "/clear");
        Assert.Empty(dev.Lines);
    }

    [Fact]
    public async Task Execute_OnServerBuffer_PlainText_WritesHint()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "hola");
        Assert.Equal(LineKind.System, s.ServerBuffer.Lines.Last().Kind);
        Assert.DoesNotContain(sent, l => l.StartsWith("PRIVMSG", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Execute_Command_WhenDisconnected_WritesNotConnected()
    {
        var (_, s, p) = await Setup(connect: false);
        p.Execute(s.ServerBuffer, "/whois bob");
        Assert.Equal(UiText.NotConnected, s.ServerBuffer.Lines.Last().Text);
        Assert.Contains("doble clic en la red", UiText.NotConnected);
        Assert.Equal(LineKind.System, s.ServerBuffer.Lines.Last().Kind);
    }

    [Fact]
    public async Task Quit_WhenFailedButMarkedToConnect_Disconnects()
    {
        var (m, s, p) = await Setup(connect: false);
        s.ResolveOptions = _ => Task.FromException<IrcConnectionOptions>(
            new NetworkSession.ConnectRefusedException("proxy socks5: indica el servidor del proxy", transient: false));
        await m.ConnectAsync(s);
        Assert.Equal(SessionState.Failed, s.State);

        p.Execute(s.ServerBuffer, "/quit");

        Assert.False(s.Entry.AutoConnect);
        Assert.Equal(SessionState.Disconnected, s.State);
        Assert.DoesNotContain(s.ServerBuffer.Lines, l => l.Text == UiText.NotConnected);
    }

    [Theory]
    [InlineData("/msg NickServ,bob identify pw", "un solo destino por mensaje: /msg destino texto")]
    [InlineData("/notice alice,bob hola", "un solo destino por mensaje: /notice destino texto")]
    [InlineData("/query NickServ,bob identify pw", "un solo destino por mensaje: /query nick [texto]")]
    [InlineData("/ctcp alice,bob version", "un solo destino por mensaje: /ctcp nick comando")]
    public async Task SeveralTargets_AreRefused_NothingSent(string input, string notice)
    {
        var (m, s, p) = await Setup();
        sent.Clear();
        p.Execute(s.ServerBuffer, input);
        Assert.Empty(sent);
        Assert.Equal(notice, s.ServerBuffer.Lines[^1].Text);
        Assert.DoesNotContain(s.Buffers, b => b.Name.Contains(','));    // Setup() ya unió #dev: ningún privado "NickServ,bob"
    }

    [Theory]
    [InlineData(":nova!u@h PRIVMSG bob,carol :hola", "bob,carol")]
    [InlineData(":bob!u@h PRIVMSG #dev,#lobby :hola", "#dev,#lobby")]
    public async Task BufferWithSeveralTargets_RefusesToSend(string line, string name)
    {
        var (_, s, p) = await Setup();
        client!.Receive(line);
        var b = s.Buffers.Single(x => x.Name == name);
        sent.Clear();
        foreach (var input in new[] { "hola", "/me saluda", "/say hola" })
        {
            p.Execute(b, input);
            Assert.Empty(sent);
            Assert.Equal("un solo destino por mensaje", b.Lines[^1].Text);
        }
    }
}
