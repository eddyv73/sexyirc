using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

/// <summary>First use and the command fixes: /join while down, bare channel names, /part, /topic, /cycle, /reconnect, /nick.</summary>
public class CommandFirstUseTests
{
    private readonly ManualTimeProvider time = new();
    private readonly List<string> sent = [];
    private readonly List<IrcClient> clients = [];
    private readonly NetworkConfig config = new()
    {
        Nick = "nova",
        Networks = [new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" }],
    };
    private IrcClient Client => clients[^1];

    private async Task<(SessionManager M, NetworkSession S, CommandProcessor P)> Setup(bool connect = true)
    {
        var m = new SessionManager(config, o =>
        {
            var c = new IrcClient(o, sent.Add, time);
            clients.Add(c);
            return c;
        }, a => a(), time, _ => { });
        var s = m.Sessions[0];
        if (connect)
        {
            await m.ConnectAsync(s);
            Client.Receive(":srv 001 nova :Welcome");
            Client.Receive(":nova!u@h JOIN #dev");
            sent.Clear();
        }
        return (m, s, new CommandProcessor(m));
    }

    private static Buffer Chan(NetworkSession s, string name) => s.Buffers.Single(b => b.Name == name);

    [Fact]
    public async Task Part_ReasonGoesAfterColon_ChannelOptional()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/part me voy");
        p.Execute(dev, "/part #otro adiós a todos");
        p.Execute(dev, "/part");
        p.Execute(dev, "/part #otro");
        Assert.Equal(["PART #dev :me voy", "PART #otro :adiós a todos", "PART #dev", "PART #otro"], sent);
    }

    [Fact]
    public async Task Part_FromServerBuffer_NeedsChannel()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/part me voy");
        Assert.Empty(sent);
        Assert.Equal("Uso: /part [#canal] [motivo]", s.ServerBuffer.Lines[^1].Text);
    }

    [Fact]
    public async Task Topic_NamedChannel_SetsThatOne()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/topic #otro nuevo tema");
        p.Execute(dev, "/topic #otro");
        p.Execute(s.ServerBuffer, "/topic #dev hola");
        p.Execute(dev, "/topic tema de dev");
        Assert.Equal(["TOPIC #otro :nuevo tema", "TOPIC #otro", "TOPIC #dev :hola", "TOPIC #dev :tema de dev"], sent);
    }

    [Fact]
    public async Task Join_WithoutPrefix_AddsHash_AndTheChannelComesToTheFront()
    {
        var (m, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/join linux");
        Assert.Equal(["JOIN #linux"], sent);
        Client.Receive(":nova!u@h JOIN #linux");
        Assert.Same(Chan(s, "#linux"), m.Active);
    }

    [Fact]
    public async Task Join_RespectsChanTypes()
    {
        var (_, s, p) = await Setup();
        Client.Receive(":srv 005 nova CHANTYPES=& :are supported");
        Assert.Equal("&", s.ChannelTypes);
        p.Execute(s.ServerBuffer, "/join linux");
        p.Execute(s.ServerBuffer, "/join &ya");
        Assert.Equal(["JOIN &linux", "JOIN &ya"], sent);
    }

    [Fact]
    public async Task Join_SeveralChannels_PrefixesEach()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/join a,#b");
        Assert.Equal(["JOIN #a,#b"], sent);
    }

    [Fact]
    public async Task Cycle_KeepsTheKeyTypedWithJoin()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/join #priv secreto");
        Client.Receive(":nova!u@h JOIN #priv");
        sent.Clear();
        p.Execute(Chan(s, "#priv"), "/cycle");
        p.Execute(Chan(s, "#priv"), "/cycle #dev");
        Assert.Equal(["PART #priv", "JOIN #priv secreto", "PART #dev", "JOIN #dev"], sent);
    }

    [Fact]
    public async Task Join_WhileDisconnected_ConnectsThenJoinsAndShowsIt()
    {
        var (m, s, p) = await Setup(connect: false);
        m.Active = s.ServerBuffer;
        p.Execute(s.ServerBuffer, "/join linux");
        Assert.Single(clients);
        Assert.Contains("entrarás a #linux al conectar", s.ServerBuffer.Lines.Select(l => l.Text).First(t => t.StartsWith("conectando a homelab")));
        Assert.DoesNotContain("JOIN #linux", sent);
        Client.Receive(":srv 001 nova :Welcome");
        Assert.Contains("JOIN #linux", sent);
        Client.Receive(":nova!u@h JOIN #linux");
        Assert.Same(Chan(s, "#linux"), m.Active);
        // A later reconnect rejoins it once, as a remembered open channel (the pending /join does not add a second JOIN).
        sent.Clear();
        await s.DisconnectAsync();
        await s.ConnectAsync();
        Client.Receive(":srv 001 nova :Welcome");
        Assert.Single(sent, l => l.StartsWith("JOIN", StringComparison.Ordinal) && l.Contains("#linux", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Join_WhileDisconnected_CancelledNickPrompt_NeverJoins()
    {
        var (m, s, p) = await Setup(connect: false);
        p.ConnectNetwork = _ => Task.FromResult(false);
        p.Execute(s.ServerBuffer, "/join #linux");
        Assert.Empty(clients);
        await m.ConnectAsync(s);
        Client.Receive(":srv 001 nova :Welcome");
        Assert.DoesNotContain("JOIN #linux", sent);
    }

    [Fact]
    public async Task Join_WhileConnecting_JustWaits()
    {
        var (m, s, p) = await Setup(connect: false);
        int connects = 0;
        p.ConnectNetwork = async x => { connects++; await m.ConnectAsync(x); return true; };
        await m.ConnectAsync(s);
        p.Execute(s.ServerBuffer, "/join #linux");
        Assert.Equal(0, connects);
        Assert.Equal("entrarás a #linux al conectar", s.ServerBuffer.Lines[^1].Text);
        Client.Receive(":srv 001 nova :Welcome");
        Assert.Contains("JOIN #linux", sent);
    }

    [Fact]
    public async Task Reconnect_DropsAndConnectsAgain_KeepingAutoConnect()
    {
        var (_, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/reconnect");
        await Task.Yield();
        Assert.Contains(sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
        Assert.Equal(2, clients.Count);
        Assert.True(s.Entry.AutoConnect);
    }

    [Fact]
    public async Task Reconnect_WhileDown_Connects()
    {
        var (_, s, p) = await Setup(connect: false);
        p.Execute(s.ServerBuffer, "/reconnect");
        Assert.Single(clients);
        Assert.DoesNotContain(sent, l => l.StartsWith("QUIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Server_WithoutArgs_Reconnects_WithHost_Connects()
    {
        var (m, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/server");
        Assert.Equal(2, clients.Count);
        p.Execute(s.ServerBuffer, "/server irc.otro.example 6667");
        Assert.Contains(m.Sessions, x => x.Entry.Host == "irc.otro.example" && x.Entry.Port == 6667 && !x.IsSaved);
    }

    [Fact]
    public async Task Connect_WithoutNick_AsksForTheSharedNick()
    {
        var (m, s, p) = await Setup(connect: false);
        int asked = 0;
        p.EnsureSharedNick = () => { asked++; return Task.FromResult(false); };
        p.Execute(s.ServerBuffer, "/connect irc.otro.example");
        Assert.Equal(1, asked);
        Assert.Single(m.Sessions);
        p.Execute(s.ServerBuffer, "/connect irc.otro.example -nick pepe");
        Assert.Equal(1, asked);
        Assert.Equal(2, m.Sessions.Count);
    }

    [Fact]
    public async Task Nick_OnceConfirmed_OffersToSaveIt_AsTheSharedNick()
    {
        var (m, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/nick luna");
        Assert.DoesNotContain(dev.Lines, l => l.Action == LineAction.SaveNick);
        Client.Receive(":nova!u@h NICK :luna");
        var offer = dev.Lines[^1];
        Assert.Equal(LineAction.SaveNick, offer.Action);
        Assert.Equal("ahora eres luna · [guardar como mi nick]", offer.Text);
        Assert.Contains(LinkFinder.ForLine(offer), l => l.Kind == LinkKind.Action && l.Target == nameof(LineAction.SaveNick));
        Assert.True(m.SaveNick(s));
        Assert.Equal("luna", config.Nick);
        Assert.Equal("", s.Entry.Nick);
    }

    [Fact]
    public async Task Nick_WithItsOwnNetworkNick_SavesThatOne()
    {
        config.Networks[0].Nick = "nova";
        var (m, s, p) = await Setup();
        p.Execute(s.ServerBuffer, "/nick luna");
        Client.Receive(":nova!u@h NICK :luna");
        Assert.Equal(LineAction.SaveNick, s.ServerBuffer.Lines[^1].Action);
        m.SaveNick(s);
        Assert.Equal("luna", s.Entry.Nick);
        Assert.Equal("nova", config.Nick);
    }

    [Fact]
    public async Task Nick_Refused_OffersNothing()
    {
        var (_, s, p) = await Setup();
        var dev = Chan(s, "#dev");
        p.Execute(dev, "/nick luna");
        Client.Receive(":srv 433 nova luna :Nickname is already in use");
        Assert.DoesNotContain(dev.Lines, l => l.Action == LineAction.SaveNick);
        Assert.DoesNotContain(s.ServerBuffer.Lines, l => l.Action == LineAction.SaveNick);
    }

    [Fact]
    public async Task Quit_SaysHowToComeBack()
    {
        var (_, s, p) = await Setup();
        p.Execute(Chan(s, "#dev"), "/quit");
        await Task.Yield();
        var texts = s.ServerBuffer.Lines.Select(l => l.Text).ToList();
        Assert.Equal("Desconectado.", texts[^2]);
        Assert.Equal(UiText.Disconnected, texts[^1]);
        Assert.Contains("/reconnect", UiText.Disconnected);
    }

    [Fact]
    public void ConnectHints_OnlyInEmptyServerBuffersOfNetworksThatAreDown_NeverLogged()
    {
        var cfg = NetworkConfig.Defaults();
        cfg.Networks[1].AutoConnect = true;
        var m = new SessionManager(cfg, o => new IrcClient(o, _ => { }, time), a => a(), time, _ => { });
        m.Sessions[2].ServerBuffer.Add(new BufferLine(time.GetUtcNow(), LineKind.System, "", "algo", false, false, false));
        m.ShowConnectHints();
        var hint = Assert.Single(m.Sessions[0].ServerBuffer.Lines);
        Assert.Equal(UiText.ConnectHint, hint.Text);
        Assert.True(hint.NoLog);
        Assert.Empty(m.Sessions[1].ServerBuffer.Lines);                   // connects by itself
        Assert.Single(m.Sessions[2].ServerBuffer.Lines);
        Assert.Contains("doble clic en la red", UiText.ConnectHint);
        Assert.Contains("/join #canal", UiText.ConnectHint);
    }

    [Fact]
    public void Defaults_NoNick_NoTestChannel()
    {
        var cfg = NetworkConfig.Defaults();
        Assert.Equal("", cfg.Nick);
        Assert.True(cfg.NickUnset);
        Assert.All(cfg.Networks, n => Assert.Equal("", n.Autojoin));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("xcv" + "2_user", true)]
    [InlineData("pepe", false)]
    public void NickUnset_TreatsTheOldDefaultAsUnset(string nick, bool unset) =>
        Assert.Equal(unset, new NetworkConfig { Nick = nick }.NickUnset);

    [Fact]
    public void UsesSharedNick_UnlessTheDirectNetworkHasItsOwn()
    {
        NetworkSession S(NetworkEntry e) => new(e, config, o => new IrcClient(o, _ => { }, time), a => a(), time, _ => { });
        Assert.True(S(new NetworkEntry()).UsesSharedNick);
        Assert.False(S(new NetworkEntry { Nick = "propio" }).UsesSharedNick);
        Assert.True(S(new NetworkEntry { Nick = "propio", ViaBouncer = true }).UsesSharedNick);
    }

    [Fact]
    public void NeedRegisteredNick_SaysHowToRegister()
    {
        var text = NumericText.Error(IrcMessageParser.Parse(":srv 477 nova #canal :Cannot join channel (+r)"));
        Assert.StartsWith("#canal: necesitas un nick registrado", text);
        Assert.Contains("/msg NickServ REGISTER contraseña email", text);
        Assert.Contains("sasl en ⋯ → editar", text);
    }
}
