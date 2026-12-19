using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Scripts;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>Scripts wired to a session: IRC events, irc.send/say/command and /script, on a harness joined to #lobby.</summary>
public class SessionScriptTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-scripts-" + Guid.NewGuid().ToString("N"));
    private SessionHarness h = null!;
    private ScriptHost host = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        h = await SessionHarness.ConnectedAsync("#lobby");
        host = new ScriptHost(h.Manager, _dir);
        h.Manager.Scripts = host;
    }

    public Task DisposeAsync()
    {
        host.Dispose();
        h.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        return Task.CompletedTask;
    }

    private void Write(string name, string js) => File.WriteAllText(Path.Combine(_dir, name), js);

    private IReadOnlyList<string> Server => h.Texts(h.Session.ServerBuffer);

    private bool ServerHas(string part) => Server.Any(x => x.Contains(part, StringComparison.Ordinal));

    private string Dump => string.Join("\n", Server);

    [Fact]
    public void MessageEvent_ReachesTheHandler()
    {
        Write("m.js", "irc.on('message', e => irc.print(e.target, [e.network, e.target, e.nick, e.text, e.private].join(' ')))");
        host.LoadAll();
        h.Receive(":bob!b@h PRIVMSG #lobby :hola");
        Assert.Equal("homelab #lobby bob hola false", h.Buffer("#lobby").Lines[^1].Text);
    }

    [Fact]
    public void OwnAndHistoryMessages_DoNotFire()
    {
        Write("m.js", "irc.on('message', e => irc.print('', 'visto ' + e.text)); irc.on('notice', e => irc.print('', 'aviso ' + e.text))");
        host.LoadAll();
        h.Receive(":nova!u@h PRIVMSG #lobby :mío");                                     // echo of our own line
        h.Session.Send(h.Buffer("#lobby"), "local");                                   // local echo
        h.Receive(":nova!u@h NOTICE #lobby :mío también");
        h.Receive(":srv BATCH +1 chathistory #lobby");
        h.Receive("@batch=1 :bob!b@h PRIVMSG #lobby :del historial");
        h.Receive(":srv BATCH -1");
        h.Receive(":bob!b@h PRIVMSG #lobby :nuevo");
        Assert.DoesNotContain(Server, x => x.Contains("mío") || x.Contains("local") || x.Contains("historial"));
        Assert.Contains("visto nuevo", Server);
    }

    [Fact]
    public void PrivateMessage_TargetIsOurNick()
    {
        Write("m.js", "irc.on('message', e => irc.print('', [e.target, e.nick, e.private, e.action].join(' ')))");
        host.LoadAll();
        h.Receive(":bob!b@h PRIVMSG nova :hola");
        h.Receive(":bob!b@h PRIVMSG nova :\u0001ACTION saluda\u0001");
        Assert.Equal(["nova bob true false", "nova bob true true"], Server.Where(x => x.StartsWith("nova ", StringComparison.Ordinal)));
    }

    [Fact]
    public void IgnoredSenders_DoNotFire()
    {
        Write("m.js", "irc.on('message', e => irc.print('', 'visto ' + e.nick))");
        host.LoadAll();
        h.Session.AddIgnore(IgnoreMasks.Normalize("bob"));
        h.Receive(":bob!b@h PRIVMSG #lobby :hola");
        h.Receive(":alice!a@h PRIVMSG #lobby :hola");
        Assert.DoesNotContain("visto bob", Server);
        Assert.Contains("visto alice", Server);
    }

    [Theory]
    [InlineData("join", "[e.nick, e.channel, e.self]", ":carol!c@h JOIN #lobby", "carol #lobby false")]
    [InlineData("part", "[e.nick, e.channel, e.reason]", ":carol!c@h PART #lobby :chao", "carol #lobby chao")]
    [InlineData("kick", "[e.nick, e.channel, e.kicked, e.reason]", ":alice!a@h KICK #lobby carol :fuera", "alice #lobby carol fuera")]
    [InlineData("nick", "[e.nick, e.newNick]", ":carol!c@h NICK carola", "carol carola")]
    [InlineData("notice", "[e.nick, e.target, e.text]", ":bob!b@h NOTICE nova :ojo", "bob nova ojo")]
    public void Events_CarryTheirFields(string type, string fields, string line, string expected)
    {
        if (type is "part" or "kick" or "nick") h.Receive(":carol!c@h JOIN #lobby");
        Write("e.js", $"irc.on('{type}', e => irc.print('', {fields}.join(' ')))");
        host.LoadAll();
        h.Receive(line);
        Assert.Equal(expected, Server[^1]);
    }

    [Fact]
    public void OwnJoin_FiresWithSelf()
    {
        Write("e.js", "irc.on('join', e => irc.print('', [e.nick, e.channel, e.self].join(' ')))");
        host.LoadAll();
        h.Receive(":nova!u@h JOIN #otro");
        Assert.Equal("nova #otro true", Server[^1]);
    }

    [Fact]
    public async Task QuitConnectDisconnect_Fire()
    {
        h.Receive(":carol!c@h JOIN #lobby");
        Write("e.js", """
            irc.on('quit', e => irc.print('', 'quit ' + e.nick + ' ' + e.reason));
            irc.on('disconnect', e => irc.print('', 'disconnect ' + e.network));
            irc.on('connect', e => irc.print('', 'connect ' + e.network));
            """);
        host.LoadAll();
        h.Receive(":carol!c@h QUIT :adiós");
        await h.ReconnectAsync();
        var t = Server.ToList();
        Assert.Equal(1, t.Count(x => x == "quit carol adiós"));
        int disconnect = t.IndexOf("disconnect homelab"), connect = t.IndexOf("connect homelab");
        Assert.True(disconnect >= 0 && connect > disconnect, Dump);
        Assert.Equal(1, t.Count(x => x == "disconnect homelab"));
    }

    [Fact]
    public void Say_GoesThroughTheClient()
    {
        Write("s.js", "irc.command('s', () => irc.say('bob', 'hola'))");
        host.LoadAll();
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/s");
        Assert.Equal("PRIVMSG bob :hola", h.Sent[^1]);
        Assert.Equal("hola", h.Buffer("bob").Lines[^1].Text);       // the query opens with our line, as /msg
    }

    [Fact]
    public void Say_SeveralTargets_IsRefused()
    {
        Write("s.js", "irc.command('s', () => irc.say('NickServ,bob', 'x'))");
        host.LoadAll();
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/s");
        Assert.True(ServerHas("error en s.js: un solo destino por mensaje"), Dump);
        Assert.Empty(h.Sent);
    }

    // A JS string literal for any text: everything but letters, digits and a few signs as \uXXXX escapes.
    private static string Js(string text) =>
        "'" + string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '#' or ' ' ? c.ToString() : $"\\u{(int)c:x4}")) + "'";

    [Theory]
    [InlineData("#x\r\nQUIT :bye")]
    [InlineData("#lobby :injected")]
    [InlineData("#")]
    [InlineData("#a\u0000b")]
    [InlineData("#lobby NickServ")]
    [InlineData("bob\r\nQUIT")]
    [InlineData("bob:x")]
    [InlineData("bob\u0002")]
    [InlineData("")]
    public void Say_InvalidTarget_IsRefused(string target)
    {
        Write("s.js", $"irc.command('s', () => irc.say({Js(target)}, 'x'))");
        host.LoadAll();
        int buffers = h.Session.Buffers.Count;
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/s");
        Assert.True(ServerHas("error en s.js: destino no válido"), Dump);
        Assert.Empty(h.Sent);
        Assert.Equal(buffers, h.Session.Buffers.Count);
    }

    [Theory]
    [InlineData("#lobby :injected")]
    [InlineData("#x\r\nQUIT")]
    [InlineData("#")]
    public void SendTo_InvalidTarget_SendsNothing_AndMakesNoBuffer(string target)
    {
        int buffers = h.Session.Buffers.Count;
        h.Session.SendTo(target, "x");
        Assert.Empty(h.Sent);
        Assert.Equal(buffers, h.Session.Buffers.Count);
        Assert.StartsWith("destino no válido: ", Server[^1]);
        Assert.Throws<ArgumentException>(() => h.Session.OpenQuery("bob\r\nQUIT"));
        Assert.Throws<ArgumentException>(() => h.Session.OpenQuery("bob:x"));
    }

    [Fact]
    public void MsgAndQuery_InvalidTarget_AreRefused()
    {
        var lobby = h.Buffer("#lobby");
        var p = new CommandProcessor(h.Manager);
        int buffers = h.Session.Buffers.Count;
        p.Execute(lobby, "/msg bob:x hola");
        Assert.Equal("destino no válido: bob:x", h.Texts(lobby)[^1]);
        p.Execute(lobby, "/query # hola");
        Assert.Equal("destino no válido: #", h.Texts(lobby)[^1]);
        Assert.Empty(h.Sent);
        Assert.Equal(buffers, h.Session.Buffers.Count);
    }

    [Fact]
    public void InboundTargetWithAColon_GoesToTheServerBuffer()
    {
        int buffers = h.Session.Buffers.Count;
        h.Receive(":bob!b@h PRIVMSG #a:b :hola");
        Assert.Equal(buffers, h.Session.Buffers.Count);
        Assert.Equal("hola", Server[^1]);
    }

    [Fact]
    public void SymbolicLinks_AreNotLoaded()
    {
        string outside = Path.Combine(Path.GetTempPath(), "sexyirc-outside-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(outside, "irc.print('', 'desde fuera')");
        try
        {
            File.CreateSymbolicLink(Path.Combine(_dir, "l.js"), outside);
            host.LoadAll();
            Assert.Contains("nombre de script no válido: l.js es un enlace", Server);
            Assert.Equal("nombre de script no válido: l.js es un enlace", host.Load("l"));
            Assert.Empty(host.Loaded);
            Assert.DoesNotContain("desde fuera", Server);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void StartupErrors_WithNoNetwork_ShowInTheFirstNetworkAdded()
    {
        var config = new NetworkConfig { Nick = "nova", Networks = [] };
        using var sessions = new SessionManager(config, o => new IrcClient(o, _ => { }, h.Time), a => a(), h.Time, _ => { });
        Write("mal.js", "x(");
        sessions.Scripts = new ScriptHost(sessions, _dir);
        sessions.Scripts.LoadAll();
        var s = sessions.AddNetwork(new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" });
        Assert.Contains(s.ServerBuffer.Lines, l => l.Text.StartsWith("error en mal.js: error de sintaxis", StringComparison.Ordinal));
    }

    [Fact]
    public void Send_CutsAtTheFirstNewline()
    {
        Write("s.js", @"irc.send('PRIVMSG bob :a\r\nQUIT'); irc.send('PRIVMSG bob :b\u0000QUIT')");
        host.LoadAll();
        Assert.Equal(["PRIVMSG bob :a", "PRIVMSG bob :b"], h.Sent);
    }

    [Fact]
    public async Task Send_NotConnected_Throws()
    {
        await h.Session.DisconnectAsync();
        h.Sent.Clear();
        Write("s.js", "irc.send('PING x')");
        Write("t.js", "irc.say('bob', 'x')");
        host.LoadAll();
        Assert.True(ServerHas("error en s.js: no conectado"), Dump);
        Assert.True(ServerHas("error en t.js: no conectado"), Dump);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task SayToNickServ_IsNeverLogged()
    {
        string logs = Path.Combine(Path.GetTempPath(), "sexyirc-scriptlog-" + Guid.NewGuid().ToString("N"));
        using var lh = await SessionHarness.ConnectedAsync(new HarnessOptions(LogRoot: logs), "#lobby");
        using var lhost = new ScriptHost(lh.Manager, _dir);
        lh.Manager.Scripts = lhost;
        try
        {
            Write("s.js", """
                irc.command('s', () => {
                  irc.say('NickServ', 'identify secreto');
                  irc.send('PRIVMSG NickServ :identify secreto');
                  irc.send('PRIVMSG NickServ,bob :identify secreto');
                  irc.say('bob', 'control');
                });
                """);
            lhost.LoadAll();
            new CommandProcessor(lh.Manager).Execute(lh.Buffer("#lobby"), "/s");
            lh.Receive(":nova!u@h PRIVMSG NickServ,bob :identify secreto");    // the server's echo of the multi-target line
            Assert.Contains("PRIVMSG NickServ :identify secreto", lh.Sent);
            var files = Directory.GetFiles(logs, "*", SearchOption.AllDirectories);
            Assert.Contains(files, f => File.ReadAllText(f).Contains("control"));   // logging works
            Assert.All(files, f => Assert.DoesNotContain("identify", File.ReadAllText(f)));
        }
        finally
        {
            if (Directory.Exists(logs)) Directory.Delete(logs, recursive: true);
        }
    }

    [Fact]
    public void SendRateLimit_20Per10s()
    {
        Write("s.js", "irc.command('s', () => { for (let i = 0; i < 25; i++) irc.send('PRIVMSG bob :' + i) })");
        host.LoadAll();
        var p = new CommandProcessor(h.Manager);
        p.Execute(h.Buffer("#lobby"), "/s");
        Assert.Equal(20, h.Sent.Count);
        Assert.True(ServerHas("error en s.js: límite de envío: 20 líneas cada 10 s"), Dump);
        h.Time.Advance(TimeSpan.FromSeconds(10));
        p.Execute(h.Buffer("#lobby"), "/s");
        Assert.Equal(40, h.Sent.Count);
    }

    [Fact]
    public void SayAndSend_ShareTheLimit()
    {
        Write("s.js", "irc.command('s', () => { for (let i = 0; i < 15; i++) { irc.say('#lobby', 'x'); irc.send('PING ' + i) } })");
        host.LoadAll();
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/s");
        Assert.Equal(20, h.Sent.Count);
    }

    [Fact]
    public void HandlerLoop_IsCut_AndTheNextEventIsHandled()
    {
        Write("m.js", "irc.on('message', e => { if (e.text === 'lento') while (true) {} else irc.print('', 'ok ' + e.text) })");
        host.LoadAll();
        h.Receive(":bob!b@h PRIVMSG #lobby :lento");
        h.Receive(":bob!b@h PRIVMSG #lobby :rápido");
        var t = Server.ToList();
        int cut = t.IndexOf("error en m.js: tardó más de 100 ms y se cortó");
        Assert.True(cut >= 0, Dump);
        Assert.True(t.IndexOf("ok rápido") > cut, Dump);
    }

    [Fact]
    public void ReplyingToAMessage_DoesNotLoop()
    {
        Write("m.js", "irc.on('message', e => irc.say(e.target, 'eco'))");
        host.LoadAll();
        h.Receive(":bob!b@h PRIVMSG #lobby :hola");
        h.Receive(":nova!u@h PRIVMSG #lobby :eco");          // a server that echoes as well
        Assert.Equal(["PRIVMSG #lobby :eco"], h.Sent);
    }

    [Fact]
    public void EventDuringAScriptCall_IsQueued_InOrder_NotReentered()
    {
        Write("a.js", "irc.on('message', e => { irc.print('', 'a-inicio ' + e.text); irc.print('', 'a-fin ' + e.text) })");
        Write("b.js", "irc.on('join', e => irc.print('', 'b ' + e.nick))");
        host.LoadAll();
        bool fired = false, inside = true;
        int calls = 0;
        host.DuringCall = () =>
        {
            calls++;
            if (fired) return;
            fired = true;
            host.Dispatch(h.Session, new ScriptEvent("join",
                new Dictionary<string, object?> { ["channel"] = "#lobby", ["nick"] = "carol", ["self"] = false }));
            inside = Server.Contains("b carol");
        };
        h.Receive(":bob!b@h PRIVMSG #lobby :uno");
        Assert.True(fired);
        Assert.False(inside);                                            // b did not run inside a's call
        Assert.Equal(["a-inicio uno", "a-fin uno", "b carol"],
            Server.Where(x => x.StartsWith("a-", StringComparison.Ordinal) || x.StartsWith("b ", StringComparison.Ordinal)));
        Assert.Equal(2, calls);                                          // a's handler, then b's from the queue
    }

    [Fact]
    public void Command_RunsWithArgsAndContext()
    {
        Write("c.js", "irc.command('saluda', (args, ctx) => irc.say(ctx.buffer, 'hola ' + args + ' ' + ctx.network))");
        host.LoadAll();
        var p = new CommandProcessor(h.Manager);
        p.Execute(h.Buffer("#lobby"), "/saluda a todos");
        Assert.Equal("PRIVMSG #lobby :hola a todos homelab", h.Sent[^1]);
        p.Execute(h.Buffer("#lobby"), "/SALUDA");
        Assert.Equal("PRIVMSG #lobby :hola  homelab", h.Sent[^1]);
    }

    [Fact]
    public void Command_CannotOverrideABuiltin()
    {
        Write("c.js", "irc.command('join', () => irc.print('', 'mío'))");
        Write("d.js", "irc.command('j', () => irc.print('', 'mío'))");
        host.LoadAll();
        Assert.True(ServerHas("error en c.js: /join ya existe"), Dump);
        Assert.True(ServerHas("error en d.js: /j ya existe"), Dump);
        new CommandProcessor(h.Manager).Execute(h.Buffer("#lobby"), "/join #otro");
        Assert.Equal("JOIN #otro", h.Sent[^1]);
        Assert.DoesNotContain("mío", Server);
    }

    [Fact]
    public void Command_TakenByAnotherScript_OrInvalid_IsRefused()
    {
        Write("a.js", "irc.command('saluda', () => {})");
        Write("b.js", "irc.command('saluda', () => {})");
        Write("c.js", "irc.command('Mal nombre', () => {})");
        Write("d.js", "irc.command('x', 'no')");
        host.LoadAll();
        Assert.True(ServerHas("error en b.js: /saluda ya existe"), Dump);
        Assert.True(ServerHas("error en c.js: nombre de comando no válido"), Dump);
        Assert.True(ServerHas("error en d.js: irc.command necesita una función"), Dump);
        Assert.Equal(["saluda"], host.Commands);
    }

    [Fact]
    public void UnknownEvent_IsATypeError()
    {
        Write("e.js", "try { irc.on('x', () => {}) } catch (e) { irc.print('', e.name + ': ' + e.message) }");
        host.LoadAll();
        Assert.Contains("TypeError: evento desconocido: x", Server);
    }

    [Fact]
    public void Command_GoneAfterUnload()
    {
        Write("c.js", "irc.command('saluda', () => irc.print('', 'hola'))");
        host.LoadAll();
        var p = new CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        p.Execute(lobby, "/script unload c");
        p.Execute(lobby, "/saluda x");
        Assert.Equal("Comando desconocido: /saluda. Usa /help.", h.Texts(lobby)[^1]);
        Assert.Empty(host.Commands);
    }

    [Fact]
    public void Help_ListsScriptCommands()
    {
        Write("hola.js", "irc.command('saluda', () => {}); irc.command('x', () => {})");
        host.LoadAll();
        var p = new CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        p.Execute(lobby, "/help");
        var t = h.Texts(lobby);
        Assert.Equal(CommandCatalog.HelpLines()[^1], t[^3]);
        Assert.Equal("comandos de scripts: /saluda, /x", t[^2]);
        Assert.Equal(SexyIRC.App.Presentation.UiText.SupportLine, t[^1]);
        p.Execute(lobby, "/help saluda");
        Assert.Equal("/saluda — comando de hola.js", h.Texts(lobby)[^1]);
        p.Execute(lobby, "/help /x");
        Assert.Equal("/x — comando de hola.js", h.Texts(lobby)[^1]);
    }

    [Fact]
    public void Help_WithoutScriptCommands_IsOnlyTheCatalog()
    {
        var p = new CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        int before = lobby.Lines.Count;
        p.Execute(lobby, "/help");
        Assert.Equal(before + CommandCatalog.HelpLines().Count + 1, lobby.Lines.Count);     // + the support line
        Assert.Equal(CommandCatalog.HelpLines()[^1], h.Texts(lobby)[^2]);
    }

    [Fact]
    public void ScriptCommand_LoadUnloadReloadList()
    {
        Write("hola.js", "irc.print('', 'cargando hola')");
        var p = new CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        string Last() => h.Texts(lobby)[^1];
        p.Execute(lobby, "/script list");
        Assert.Equal($"no hay scripts cargados · carpeta: {_dir}", Last());
        p.Execute(lobby, "/script load hola");
        Assert.Equal("script hola.js cargado", Last());
        p.Execute(lobby, "/script list");
        Assert.Equal("scripts: hola.js", Last());
        p.Execute(lobby, "/script reload");
        Assert.Equal("script hola.js cargado", Last());
        p.Execute(lobby, "/script reload hola.js");
        Assert.Equal("script hola.js cargado", Last());
        Assert.Equal(3, Server.Count(x => x == "cargando hola"));
        p.Execute(lobby, "/script unload hola");
        Assert.Equal("script hola.js descargado", Last());
        p.Execute(lobby, "/script load ../x");
        Assert.Equal("nombre de script no válido", Last());
        p.Execute(lobby, "/script");
        Assert.Equal("Uso: /script load|unload|reload|list [nombre]", Last());
        p.Execute(lobby, "/script load");
        Assert.Equal("Uso: /script load|unload|reload|list [nombre]", Last());
    }

    [Fact]
    public void ScriptCommand_WithoutAHost_SaysSo()
    {
        h.Manager.Scripts = null;
        var lobby = h.Buffer("#lobby");
        new CommandProcessor(h.Manager).Execute(lobby, "/script list");
        Assert.Equal("los scripts no están disponibles", h.Texts(lobby)[^1]);
    }

    [Fact]
    public async Task ScriptCommand_WorksOffline()
    {
        await h.Session.DisconnectAsync();
        var lobby = h.Buffer("#lobby");
        new CommandProcessor(h.Manager).Execute(lobby, "/script list");
        Assert.StartsWith("no hay scripts cargados", h.Texts(lobby)[^1]);
    }

    [Fact]
    public async Task HostBuiltBeforeAutoConnect_ReceivesTheFirstConnectionEvents()
    {
        var time = new ManualTimeProvider();
        var sent = new List<string>();
        IrcClient? client = null;
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks = [new NetworkEntry { Name = "homelab", Host = "irc.homelab.example", AutoConnect = true }],
        };
        Write("c.js", "irc.on('connect', e => irc.print('', 'conectado a ' + e.network)); irc.on('join', e => irc.print('', 'entré a ' + e.channel))");
        var sessions = MainWindow.LoadScripts(
            new SessionManager(config, o => client = new IrcClient(o, sent.Add, time), a => a(), time, _ => { }),
            _dir);
        try
        {
            Assert.Equal(["c.js"], sessions.Scripts!.Loaded);
            await sessions.ConnectAutoAsync();
            client!.Receive(":srv 001 nova :Welcome");
            client.Receive(":nova!u@h JOIN #lobby");
            var t = sessions.Sessions[0].ServerBuffer.Lines.Select(l => l.Text).ToList();
            Assert.Contains("conectado a homelab", t);
            Assert.Contains("entré a #lobby", t);
        }
        finally
        {
            sessions.Dispose();
        }
    }
}
