using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

/// <summary>
/// "--journey &lt;dir&gt;": a first-time user's session against a scripted IRC server on loopback, as the real app would
/// run it (real IrcClient, real SessionManager, the default config of a first start). Every step saves a screenshot
/// and writes what the user would read to journey.txt, for a UX review. Never touches the user's folders or the network.
/// </summary>
internal static class Journey
{
    private static string _dir = "";
    private static StreamWriter _log = null!;
    private static int _step;

    public static void Run(string dir)
    {
        _dir = Directory.CreateDirectory(dir).FullName;
        _log = new StreamWriter(Path.Combine(_dir, "journey.txt"), append: false) { AutoFlush = true };
        using var ircd = new MiniIrcd(takenNicks: ["pepe"]);

        // 1. First start: the default config, nothing connected yet (the real app would also try Libera.Chat).
        var config = NetworkConfig.Defaults();
        var sessions = new SessionManager(config, o => new IrcClient(o), a => Dispatcher.UIThread.Post(a),
            save: _ => { }, log: null);
        var window = new MainWindow(sessions, config, save: _ => { }, askTerms: true);
        SexyIRC.App.Views.TermsDialog? terms = null;
        window.TermsDialogOpened += (_, d) => terms = d;
        window.Show();
        Pump(() => terms is not null, 3000);
        if (terms is null) throw new InvalidOperationException("journey: no moderation notice at first start");
        Shot(terms, $"{++_step:00}-aviso-moderacion");
        Note($"aviso '{terms.HeaderText.Text}': {terms.MessageText.Text!.ReplaceLineEndings(" ")}");
        terms.AcceptButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Pump();
        if (!config.AcceptedTerms) throw new InvalidOperationException("journey: [acepto] did not save the notice");
        Step("primer-arranque", window, sessions,
            $"redes por defecto: {string.Join(", ", config.Networks.Select(n => $"{n.Name} (autoconnect={n.AutoConnect}, autojoin='{n.Autojoin}')"))}; nick por defecto '{config.Nick}'");

        // 2. Add a network: the empty "agregar red" dialog, then filled in.
        var dialog = new NetworkDialog(config, null);
        dialog.Show();
        Pump();
        Shot(dialog, "dialogo-agregar-vacio");
        Note($"dialog header '{dialog.HeaderText.Text}', save button '{dialog.SaveButton.Content}'");
        dialog.Close();

        var entry = new NetworkEntry { Name = "PruebaNet", Host = "127.0.0.1", Port = ircd.Port, UseTls = false, Autojoin = "" };
        var net = sessions.AddNetwork(entry);
        sessions.Active = net.ServerBuffer;
        sessions.ShowConnectHints();
        Step("red-sin-conectar", window, sessions, "agregó PruebaNet sin conectarla");

        // /join on the network that is down: it connects, but first asks for the nick (never chosen yet).
        SexyIRC.App.Views.NickPromptDialog? prompt = null;
        window.NickPromptOpened += (_, d) => prompt = d;
        Type(window, "/join #ayuda");
        Pump(() => prompt is not null, 3000);
        if (prompt is null) throw new InvalidOperationException("journey: no nick prompt on /join");
        prompt.NickBox.Text = "1pepe";
        Pump();                                        // TextChanged first: it would clear the reason
        prompt.TryAccept();
        Shot(prompt, $"{++_step:00}-nick-no-valido");
        Note($"nick '1pepe': {prompt.ErrorText.Text}");
        prompt.NickBox.Text = "pepe";
        Pump();
        Shot(prompt, $"{++_step:00}-elige-tu-nick");
        prompt.TryAccept();
        Pump(() => net.State == SessionState.Connected && sessions.Active?.Name == "#ayuda", 8000);
        Pump(null, 1200);
        Step("conectado-nick-ocupado", window, sessions,
            $"eligió 'pepe' (config.Nick='{config.Nick}'); state={net.State}, nick final='{net.Nick}' (el servidor rechazó 'pepe'); canal al frente={sessions.Active?.Name}");
        sessions.Active = net.ServerBuffer;

        // 3. Plain text typed in the server buffer (a newcomer's first try).
        Type(window, "hola?");
        Pump(null, 300);
        Step("texto-en-buffer-servidor", window, sessions, "escribió 'hola?' en el buffer del servidor");

        // 4. /join a channel without '#'.
        Type(window, "/join linux");
        Pump(() => sessions.Active?.Name == "#linux" && sessions.Active.Lines.Count > 2, 5000);
        Pump(null, 1800);   // the bot greets after a moment
        Step("join-canal", window, sessions, "escribió '/join linux'");
        sessions.Active = net.Buffers.First(b => b.Name == "#ayuda");

        // 5. Say something; the bot answers with a mention.
        Type(window, "hola, alguien sabe configurar los scripts?");
        Pump(null, 1800);
        Step("mensaje-y-mencion", window, sessions, "escribió un mensaje en #ayuda");

        // 6. /msg a nick: a private buffer.
        Type(window, "/msg ana gracias!");
        Pump(null, 1500);
        Step("privado", window, sessions, "escribió '/msg ana gracias!'");

        // 7. Back to the channel; /whois.
        sessions.Active = net.Buffers.First(b => b.Name == "#ayuda");
        Type(window, "/whois bob");
        Pump(null, 800);
        Step("whois", window, sessions, "escribió '/whois bob' en #ayuda");

        // 7b. ↑ recalls what was sent in this buffer; Tab completes a nick from a prefix.
        window.Prompt.FocusInput();
        PressKey(window, Key.Up);
        string recalled = window.Prompt.InputText;
        window.Prompt.SetInput("an");
        PressKey(window, Key.Tab);
        Step("historial-y-tab", window, sessions, $"↑ en el prompt recuperó '{recalled}'; 'an' + Tab → '{window.Prompt.InputText}'");
        window.Prompt.SetInput("");

        // 8. /list: the channel list panel.
        Type(window, "/list");
        Pump(() => window.Channels.IsOpen, 3000);
        Pump(null, 300);
        Step("list", window, sessions, $"panel de canales abierto={window.Channels.IsOpen}");
        window.Channels.Close();
        Pump();

        // 9. /help.
        Type(window, "/help");
        Pump(null, 300);
        Step("help", window, sessions, "escribió '/help'");

        // 10. An unknown command and a typo.
        Type(window, "/jion #linux");
        Pump(null, 300);
        Step("comando-desconocido", window, sessions, "escribió '/jion #linux'");

        // 11. The palette with an empty query.
        window.Palette.Open();
        Pump(null, 200);
        Step("paleta", window, sessions, "abrió la paleta (Ctrl/⌘+K)");
        window.Palette.Close();
        Pump();

        // 12. The connection drops (network failure): what the user sees, and whether it comes back by itself.
        sessions.Active = net.Buffers.First(b => b.Name == "#ayuda");
        ircd.DropAll();
        Pump(null, 1500);
        Step("caida-conexion", window, sessions, $"el servidor cortó la conexión; state={net.State}");
        Pump(() => net.State == SessionState.Connected && ircd.Connections >= 2, 25000);
        Pump(null, 2000);
        Step("reconexion", window, sessions, $"tras esperar: state={net.State}, conexiones al servidor={ircd.Connections}, " +
                                             $"canales unidos={string.Join(",", net.Buffers.Where(b => b.IsJoined).Select(b => b.Name))}");

        // 13. A network that does not answer (closed port), and TLS against a plain-text server.
        int closed = FreePort();
        var dead = sessions.AddNetwork(new NetworkEntry { Name = "Caida", Host = "127.0.0.1", Port = closed, UseTls = false });
        sessions.Active = dead.ServerBuffer;
        _ = sessions.ConnectAsync(dead);
        Pump(() => dead.State is SessionState.Failed or SessionState.Disconnected && dead.ServerBuffer.Lines.Count > 0, 8000);
        Pump(null, 500);
        Step("puerto-cerrado", window, sessions, $"state={dead.State}");

        var tls = sessions.AddNetwork(new NetworkEntry { Name = "TlsMal", Host = "127.0.0.1", Port = ircd.Port, UseTls = true });
        sessions.Active = tls.ServerBuffer;
        _ = sessions.ConnectAsync(tls);
        // The TLS handshake never completes against plain text: the 20 s connect limit ends it.
        Pump(() => tls.State is SessionState.Failed or SessionState.Disconnected && tls.ServerBuffer.Lines.Count > 1, 25000);
        Pump(null, 500);
        Step("tls-contra-texto-plano", window, sessions, $"state={tls.State}");

        var nxdomain = sessions.AddNetwork(new NetworkEntry { Name = "NoExiste", Host = "irc.no-existe.invalid", Port = 6697, UseTls = true });
        sessions.Active = nxdomain.ServerBuffer;
        _ = sessions.ConnectAsync(nxdomain);
        Pump(() => nxdomain.State is SessionState.Failed or SessionState.Disconnected && nxdomain.ServerBuffer.Lines.Count > 0, 10000);
        Pump(null, 500);
        Step("host-inexistente", window, sessions, $"state={nxdomain.State}");

        // 14. Kicked from the channel.
        sessions.Active = net.Buffers.First(b => b.Name == "#ayuda");
        ircd.Broadcast($":ana!ana@prueba.net KICK #ayuda {net.Nick} :sin spam por favor");
        Pump(null, 800);
        Step("expulsado", window, sessions, "ana lo expulsó de #ayuda");

        // 15. A narrow window (minimum size).
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Pump(null, 300);
        Step("ventana-minima", window, sessions, $"ventana {window.MinWidth}x{window.MinHeight}");

        foreach (var s in sessions.Sessions.ToList()) _ = sessions.DisconnectAsync(s);
        Pump(null, 300);
        window.Close();
        Console.WriteLine($"OK: journey saved to {_dir}");
    }

    private static void Type(MainWindow window, string text)
    {
        var input = window.Prompt.Input;
        input.Text = text;
        input.CaretIndex = text.Length;
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = input });
        Pump();
    }

    private static void PressKey(MainWindow window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Pump();
    }

    private static void Step(string name, MainWindow window, SessionManager sessions, string what)
    {
        _step++;
        string file = $"{_step:00}-{name}.png";
        Shot(window, Path.GetFileNameWithoutExtension(file), numbered: false);
        var b = sessions.Active;
        _log.WriteLine($"## {_step:00} {name}");
        _log.WriteLine($"acción: {what}");
        _log.WriteLine($"buffer activo: {b?.Name ?? "(ninguno)"} · prompt habilitado={window.Prompt.Input.IsEnabled} · prompt='{window.Prompt.InputText}'");
        if (b is not null)
            foreach (var l in b.Lines.TakeLast(14))
                _log.WriteLine($"  [{l.Kind}{(l.IsMention ? ",mención" : "")}] {(l.Nick.Length > 0 ? "<" + l.Nick + "> " : "")}{l.Text}");
        _log.WriteLine($"captura: {file}");
        _log.WriteLine();
    }

    private static void Note(string text) => _log.WriteLine("  nota: " + text);

    private static void Shot(Avalonia.Controls.TopLevel top, string name, bool numbered = false)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        var frame = top.CaptureRenderedFrame();
        frame?.Save(Path.Combine(_dir, name + ".png"));
    }

    /// <summary>Runs the UI loop until <paramref name="until"/> holds or <paramref name="ms"/> pass.</summary>
    private static void Pump(Func<bool>? until = null, int ms = 100)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (until is not null && until()) return;
            Thread.Sleep(10);
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}

/// <summary>
/// A small scripted IRC server on loopback: registration (with taken nicks), MOTD, JOIN with topic and names, a bot
/// ("ana") that greets and answers mentions and private messages, WHOIS, LIST, PING; <see cref="DropAll"/> cuts every
/// connection like a network failure.
/// </summary>
internal sealed class MiniIrcd : IDisposable
{
    private const string Host = "prueba.net";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<Client, byte> _clients = new();
    private readonly HashSet<string> _taken;
    private int _connections;

    public MiniIrcd(IEnumerable<string> takenNicks)
    {
        _taken = new HashSet<string>(takenNicks, StringComparer.OrdinalIgnoreCase);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoop();
    }

    public int Port { get; }
    public int Connections => _connections;

    public void DropAll()
    {
        foreach (var c in _clients.Keys) c.Drop();
    }

    public void Broadcast(string line)
    {
        foreach (var c in _clients.Keys) c.Send(line);
    }

    private async Task AcceptLoop()
    {
        while (true)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(); }
            catch { return; }
            Interlocked.Increment(ref _connections);
            var c = new Client(tcp);
            _clients[c] = 0;
            _ = Serve(c);
        }
    }

    private async Task Serve(Client c)
    {
        string? nick = null;
        bool user = false, capOpen = false, registered = false;
        var joined = new List<string>();
        try
        {
            while (await c.ReadLine() is { } line)
            {
                var w = line.Split(' ');
                string cmd = w[0].ToUpperInvariant();
                string Trailing() => line.Contains(" :") ? line[(line.IndexOf(" :", StringComparison.Ordinal) + 2)..] : (w.Length > 2 ? w[2] : "");
                switch (cmd)
                {
                    case "CAP" when w.Length > 1 && w[1] == "LS": capOpen = true; c.Send($":{Host} CAP * LS :"); break;
                    case "CAP" when w.Length > 1 && w[1] == "REQ": c.Send($":{Host} CAP * NAK :{Trailing()}"); break;
                    case "CAP" when w.Length > 1 && w[1] == "END": capOpen = false; break;
                    case "NICK" when w.Length > 1:
                        string wanted = w[1].TrimStart(':');
                        if (_taken.Contains(wanted)) { c.Send($":{Host} 433 {nick ?? "*"} {wanted} :Nickname is already in use"); break; }
                        if (registered) c.Send($":{nick}!u@local NICK :{wanted}");
                        nick = wanted;
                        break;
                    case "USER": user = true; break;
                    case "PING": c.Send($":{Host} PONG {Host} :{Trailing()}"); break;
                    case "JOIN" when registered && w.Length > 1:
                        foreach (var ch in w[1].Split(','))
                        {
                            joined.Add(ch);
                            c.Send($":{nick}!u@local JOIN {ch}");
                            c.Send($":{Host} 332 {nick} {ch} :Canal de ayuda de PruebaNet · pregunta sin miedo");
                            c.Send($":{Host} 353 {nick} = {ch} :@ana +bob carla {nick}");
                            c.Send($":{Host} 366 {nick} {ch} :End of /NAMES list.");
                            string me = nick!;
                            _ = Task.Delay(900).ContinueWith(_ => c.Send($":ana!ana@prueba.net PRIVMSG {ch} :hola {me}, bienvenido a {ch}"));
                        }
                        break;
                    case "PART" when w.Length > 1: c.Send($":{nick}!u@local PART {w[1]}"); break;
                    case "PRIVMSG" when w.Length > 1:
                        string target = w[1], text = Trailing();
                        if (target.StartsWith('#'))
                        {
                            string me = nick!;
                            _ = Task.Delay(700).ContinueWith(_ =>
                                c.Send($":bob!bob@prueba.net PRIVMSG {target} :{me}: mira /help, y la guía de scripts en docs/scripts.md"));
                        }
                        else if (target.Equals("ana", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = Task.Delay(500).ContinueWith(_ => c.Send($":ana!ana@prueba.net PRIVMSG {nick} :de nada :)"));
                        }
                        break;
                    case "WHOIS" when w.Length > 1:
                        string who = w[^1];
                        c.Send($":{Host} 311 {nick} {who} {who} prueba.net * :{who} de pruebas");
                        c.Send($":{Host} 319 {nick} {who} :+#ayuda");
                        c.Send($":{Host} 312 {nick} {who} {Host} :Servidor de pruebas");
                        c.Send($":{Host} 317 {nick} {who} 42 1700000000 :seconds idle, signon time");
                        c.Send($":{Host} 318 {nick} {who} :End of /WHOIS list.");
                        break;
                    case "LIST":
                        c.Send($":{Host} 321 {nick} Channel :Users  Name");
                        c.Send($":{Host} 322 {nick} #ayuda 4 :Canal de ayuda de PruebaNet");
                        c.Send($":{Host} 322 {nick} #linux 812 :Todo sobre Linux · sé amable");
                        c.Send($":{Host} 322 {nick} #dotnet 230 :C# y .NET");
                        c.Send($":{Host} 322 {nick} #random 57 :de todo un poco");
                        c.Send($":{Host} 323 {nick} :End of /LIST");
                        break;
                    case "MODE" when w.Length > 1 && w[1].StartsWith('#'):
                        if (w.Length == 2) c.Send($":{Host} 324 {nick} {w[1]} +nt");
                        break;
                    case "QUIT": c.Drop(); return;
                }
                if (!registered && nick is not null && user && !capOpen)
                {
                    registered = true;
                    c.Send($":{Host} 001 {nick} :Bienvenido a PruebaNet, {nick}");
                    c.Send($":{Host} 002 {nick} :Your host is {Host}, running miniircd-1.0");
                    c.Send($":{Host} 003 {nick} :This server was created today");
                    c.Send($":{Host} 004 {nick} {Host} miniircd-1.0 io ntklovb");
                    c.Send($":{Host} 005 {nick} CHANTYPES=# PREFIX=(ov)@+ NETWORK=PruebaNet CHANMODES=b,k,l,nt :are supported by this server");
                    c.Send($":{Host} 375 {nick} :- {Host} Message of the day -");
                    c.Send($":{Host} 372 {nick} :- Bienvenido a PruebaNet. Únete a #ayuda si es tu primera vez.");
                    c.Send($":{Host} 376 {nick} :End of /MOTD command.");
                }
            }
        }
        catch { }
        finally
        {
            _clients.TryRemove(c, out _);
        }
    }

    public void Dispose()
    {
        _listener.Stop();
        DropAll();
    }

    private sealed class Client
    {
        private readonly TcpClient _tcp;
        private readonly StreamReader _r;
        private readonly StreamWriter _w;
        private readonly object _lock = new();

        public Client(TcpClient tcp)
        {
            _tcp = tcp;
            var s = tcp.GetStream();
            var utf8 = new UTF8Encoding(false);
            _r = new StreamReader(s, utf8, false, leaveOpen: true);
            _w = new StreamWriter(s, utf8, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
        }

        public Task<string?> ReadLine() => _r.ReadLineAsync();

        public void Send(string line)
        {
            lock (_lock)
            {
                try { _w.WriteLine(line); } catch { }
            }
        }

        public void Drop()
        {
            try { _tcp.Client.LingerState = new LingerOption(true, 0); } catch { }
            _tcp.Close();
        }
    }
}
