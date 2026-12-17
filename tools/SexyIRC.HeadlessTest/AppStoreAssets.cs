using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Core.Irc;

/// <summary>
/// "--appstore &lt;dir&gt;": the Mac App Store screenshots (16:10). Each scene is the real main window, 1440x900 points,
/// rendered at 2x (2880x1800) and at 1x (1440x900), from demo content only: fake nicks, fake servers under
/// example.net, nothing read from the user's configuration, nothing sent to the network.
/// Writes raw/&lt;size&gt;/NN-name.png (the bare window) and &lt;locale&gt;/&lt;size&gt;/NN-name.png (with a caption band).
/// </summary>
internal static class AppStoreAssets
{
    private const string Green = "#7EE08A", Blue = "#6CCFF6", Pink = "#E7A0E0";
    private const double W = 1440, H = 900;
    private static readonly (int W, int H)[] Sizes = [(2880, 1800), (1440, 900)];

    public static void Render(string outDir)
    {
        var scenes = new List<(string Name, string Es, string En, Func<double, Bitmap> Render)>
        {
            ("01-chat", "IRC rápido, hecho para el teclado", "Fast IRC, built for the keyboard", Chat),
            ("02-palette", "Ctrl+K: salta a cualquier canal o red", "Ctrl+K: jump to any channel or network", Palette),
            ("03-channels", "Descubre canales con /list", "Discover channels with /list", ChannelList),
            ("04-network", "TLS, SASL y proxy SOCKS5 por red", "TLS, SASL and SOCKS5 proxy per network", NetworkDialogScene),
            ("05-dcc", "Privados, WHOIS y DCC directo", "Private chats, WHOIS and direct DCC", Dcc),
            ("06-accents", "Una terminal moderna, cuatro acentos", "A modern terminal, four accents", Accents),
            ("07-search", "Busca en cualquier conversación", "Search any conversation", Search),
        };
        foreach (var (name, es, en, render) in scenes)
        {
            foreach (var (w, h) in Sizes)
            {
                double scale = w / W;
                using var raw = render(scale);
                Save(raw, Path.Combine(outDir, "raw", $"{w}x{h}", name + ".png"));
                using (var es1 = Captioned(raw, es, w, h)) Save(es1, Path.Combine(outDir, "es-MX", $"{w}x{h}", name + ".png"));
                using (var en1 = Captioned(raw, en, w, h)) Save(en1, Path.Combine(outDir, "en-US", $"{w}x{h}", name + ".png"));
            }
        }
        Console.WriteLine("OK: App Store screenshots rendered");
    }

    // ---- rendering -------------------------------------------------------------------------------------------

    private static void Pump()
    {
        for (int i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Save(Bitmap bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // App Store Connect refuses screenshots with an alpha channel: flatten to opaque RGB.
        using var ms = new MemoryStream();
        bitmap.Save(ms);
        ms.Position = 0;
        using var decoded = SkiaSharp.SKBitmap.Decode(ms);
        using var opaque = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(decoded.Width, decoded.Height,
            SkiaSharp.SKColorType.Rgb888x, SkiaSharp.SKAlphaType.Opaque));
        using (var canvas = new SkiaSharp.SKCanvas(opaque))
        {
            canvas.Clear(SkiaSharp.SKColors.Black);
            canvas.DrawBitmap(decoded, 0, 0);
        }
        using var file = File.Create(path);
        opaque.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 100);
        Console.WriteLine($"OK: {path}");
    }

    /// <summary>The visual at <paramref name="scale"/> (2 = Retina), as a bitmap of its own size times the scale.</summary>
    private static RenderTargetBitmap Snap(Visual visual, Size size, double scale)
    {
        NoShadows(visual);
        Pump();
        var bmp = new RenderTargetBitmap(new PixelSize((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        bmp.Render(visual);
        return bmp;
    }

    // A BoxShadow (palette, /list panel) breaks a high-dpi RenderTargetBitmap: the content inside comes out zoomed,
    // clipped or blank. On the near-black background the shadow is barely visible, so it goes from every size alike.
    private static void NoShadows(Visual root)
    {
        foreach (var b in root.GetVisualDescendants().OfType<Border>().Where(b => b.BoxShadow.Count > 0).ToList())
            b.BoxShadow = default;
    }

    /// <summary>A standalone control laid out at <paramref name="size"/> and rendered.</summary>
    private static RenderTargetBitmap Compose(Control root, Size size, double scale)
    {
        var host = new Window
        {
            Width = size.Width, Height = size.Height, SystemDecorations = SystemDecorations.None,
            Background = Brushes.Black, Content = root,
        };
        host.Show();
        Pump();
        var bmp = Snap(root, size, scale);
        host.Close();
        return bmp;
    }

    /// <summary>
    /// A 96-dpi copy: an Image showing a high-dpi RenderTargetBitmap draws it zoomed, a decoded PNG scales as expected.
    /// </summary>
    private static Bitmap Plain(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms);
        ms.Position = 0;
        return new Bitmap(ms);
    }

    private static FontFamily Mono => (FontFamily)Application.Current!.FindResource("MonoFont")!;

    /// <summary>The window (scaled down) under a big caption, on the app's dark background.</summary>
    private static Bitmap Captioned(Bitmap raw, string caption, int w, int h)
    {
        // Laid out in 1440x900 points and rendered at w/1440.
        const double band = 150, shotW = 1160, shotH = shotW * H / W;    // 1160x725
        var shotTop = band;
        var canvas = new Canvas { Width = W, Height = H, Background = new SolidColorBrush(Color.Parse("#0A0C0B")) };
        var title = new TextBlock
        {
            Text = caption, FontFamily = Mono, FontWeight = FontWeight.SemiBold, FontSize = 46,
            Foreground = new SolidColorBrush(Color.Parse("#E8EDE7")), Width = W, TextAlignment = TextAlignment.Center,
        };
        Canvas.SetTop(title, 46);
        canvas.Children.Add(title);
        var bar = new Border { Width = 56, Height = 5, Background = new SolidColorBrush(Color.Parse(Green)) };
        Canvas.SetLeft(bar, (W - 56) / 2);
        Canvas.SetTop(bar, 118);
        canvas.Children.Add(bar);

        var frame = new Border
        {
            Width = shotW + 2, Height = shotH + 2, CornerRadius = new CornerRadius(12), ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.Parse("#2E3530")), BorderThickness = new Thickness(1),
            Child = new Image { Source = Plain(raw), Width = shotW, Height = shotH, Stretch = Stretch.Fill },
        };
        RenderOptions.SetBitmapInterpolationMode(frame.Child, BitmapInterpolationMode.HighQuality);
        Canvas.SetLeft(frame, (W - shotW) / 2 - 1);
        Canvas.SetTop(frame, shotTop - 1);
        canvas.Children.Add(frame);
        return Compose(canvas, new Size(W, H), w / W);
    }

    // ---- demo content ----------------------------------------------------------------------------------------

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(DateTime.Today.AddHours(19).AddMinutes(32));
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoTimer();
        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Demo
    {
        public required SessionManager Sessions { get; init; }
        public required NetworkConfig Config { get; init; }
        public required Dictionary<string, IrcClient> Clients { get; init; }
        public required FixedClock Clock { get; init; }
        public required string DccFolder { get; init; }
        public void Feed(string network, string line)
        {
            // Lines with a server-time tag move the clock too, so untagged events after them keep the order.
            if (line.StartsWith("@time=", StringComparison.Ordinal))
                Clock.Now = DateTimeOffset.Parse(line[6..line.IndexOf(' ')], CultureInfo.InvariantCulture).AddSeconds(1);
            Clients[network].Receive(line);
        }
        public static string T(int h, int m) =>
            "@time=" + new DateTimeOffset(DateTime.Today.AddHours(h).AddMinutes(m)).UtcDateTime
                .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    }

    private static Demo Build()
    {
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks =
            {
                new NetworkEntry { Name = "ExampleNet", Host = "irc.example.net" },
                new NetworkEntry { Name = "Nebula", Host = "irc.nebula.example.net" },
                new NetworkEntry { Name = "Aurora", Host = "irc.aurora.example.net" },
            },
        };
        var clock = new FixedClock();
        var clients = new Dictionary<string, IrcClient>();
        string dccFolder = Path.Combine(Path.GetTempPath(), "sexyirc-appstore-dcc-" + Guid.NewGuid().ToString("N"));
        var sessions = new SessionManager(config, options =>
        {
            var client = new IrcClient(options, _ => { }, clock);
            clients[options.DisplayName ?? options.Host] = client;
            return client;
        }, a => a(), clock, _ => { }, log: null, dcc: new DccOptions { DownloadFolder = dccFolder, GatewayAddress = () => null });
        foreach (var s in sessions.Sessions)
            s.ResolveOptions = e => Task.FromResult(e.ToConnectionOptions(config));
        var demo = new Demo { Sessions = sessions, Config = config, Clients = clients, Clock = clock, DccFolder = dccFolder };
        string T(int h, int m) => Demo.T(h, m);

        // ExampleNet
        var ex = sessions.Sessions[0];
        sessions.ConnectAsync(ex).GetAwaiter().GetResult();
        void E(string l) => demo.Feed("ExampleNet", l);
        E(":irc.example.net CAP * LS :away-notify server-time");
        E(":irc.example.net 001 nova :Welcome to ExampleNet");
        foreach (var ch in new[] { "#dev", "#general", "#música", "#ayuda" })
            E($":nova!nova@user/nova JOIN {ch}");
        E(":irc.example.net 332 nova #dev :Desarrollo · revisiones de código y despliegues · sé amable");
        E(":irc.example.net 353 nova = #dev :@luna @ana +bob nova rex mila tomás iris leo sol");
        E(":irc.example.net 366 nova #dev :End of /NAMES list.");
        E(":irc.example.net 324 nova #dev +nt");
        E(":irc.example.net 332 nova #música :Lo que suena hoy · comparte tu lista");
        E(":irc.example.net 353 nova = #música :@sol luna ana leo nova +iris kai");
        E(":irc.example.net 366 nova #música :End of /NAMES list.");
        E(":irc.example.net 324 nova #música +nt");

        E($"{T(20, 6)} :sol!s@user/sol PRIVMSG #dev :buenas noches 🌙");
        E($"{T(20, 8)} :ana!a@user/ana PRIVMSG #dev :la rama de hoy ya pasó todas las pruebas");
        E($"{T(20, 9)} :rex!r@user/rex PRIVMSG #dev :¿incluye el arreglo de reconexión?");
        E($"{T(20, 10)} :ana!a@user/ana PRIVMSG #dev :sí, ahora reintenta solo y vuelve a entrar a los canales");
        E($"{T(20, 12)} :mila!m@user/mila PRIVMSG #dev :lo probé con la laptop dormida toda la tarde, perfecto");
        E($"{T(20, 15)} :leo!l@user/leo PRIVMSG #dev :¿y el modo oscuro nuevo? se ve muy limpio");
        E($"{T(20, 16)} :luna!l@user/luna PRIVMSG #dev :gracias leo, le bajé el contraste a los eventos");
        E($"{T(20, 22)} :bob!b@user/bob PRIVMSG #dev :subí el benchmark del parser: 2x más rápido 🚀");
        E($"{T(20, 24)} :iris!i@user/iris PRIVMSG #dev :wow, ¿con qué datos?");
        E($"{T(20, 25)} :bob!b@user/bob PRIVMSG #dev :un log de 500 mil líneas, está en el repo");
        E($"{T(20, 31)} :luna!l@user/luna PRIVMSG #dev :buenas, ¿alguien revisó el PR del parser?");
        E($"{T(20, 32)} :bob!b@user/bob PRIVMSG #dev :yo lo miré, se ve bien; solo un test falla en CI");
        E($"{T(20, 33)} :ana!a@user/ana PRIVMSG #dev :ese test es inestable, lo arreglo en un rato");
        E($"{T(20, 35)} :kai!k@user/kai JOIN #dev");
        E($"{T(20, 36)} :kai!k@user/kai PRIVMSG #dev :hola a todos 👋");
        E($"{T(20, 38)} :nova!nova@user/nova PRIVMSG #dev :luna: ya lo aprobé, puedes hacer merge");
        E($"{T(20, 39)} :luna!l@user/luna PRIVMSG #dev :gracias nova 🙌 sale en la versión de hoy");
        E($"{T(20, 41)} :rex!r@user/rex PRIVMSG #dev :¿el despliegue es a las 22:00?");
        E($"{T(20, 42)} :ana!a@user/ana PRIVMSG #dev :sí, notas en https://notes.example.net/release");
        E($"{T(20, 44)} :mila!m@user/mila PRIVMSG #dev :yo me encargo del changelog");
        E($"{T(20, 45)} :bob!b@user/bob PRIVMSG #dev :nova: ¿puedes mirar el issue #42 cuando tengas un momento?");
        E($"{T(20, 46)} :tomás!t@user/tomas PART #dev :hasta mañana");
        E($"{T(20, 47)} :iris!i@user/iris PRIVMSG #dev :\u0001ACTION se prepara un café ☕\u0001");
        E($"{T(20, 48)} :leo!l@user/leo PRIVMSG #dev :tip: Tab completa nicks y Ctrl+F busca en el canal");
        E($"{T(20, 50)} :nova!nova@user/nova PRIVMSG #dev :bob: claro, lo veo después de cenar");

        E($"{T(19, 40)} :leo!l@user/leo PRIVMSG #música :buenas 🎧 ¿qué están escuchando?");
        E($"{T(19, 42)} :ana!a@user/ana PRIVMSG #música :un disco de bossa que me recomendaron ayer");
        E($"{T(19, 44)} :luna!l@user/luna PRIVMSG #música :\u0002ana\u0002: pásalo, me encanta la bossa");
        E($"{T(19, 47)} :sol!s@user/sol PRIVMSG #música :\u000313♪\u000f ahora suena: \u000308Clair de Lune\u000f · Debussy");
        E($"{T(19, 50)} :mar!m@user/mar JOIN #música");
        E($"{T(19, 51)} :mar!m@user/mar PRIVMSG #música :hola 👋 ¿aceptan recomendaciones de rock?");
        E($"{T(19, 52)} :sol!s@user/sol PRIVMSG #música :mar: siempre, el canal es de todos");
        E($"{T(19, 55)} :mar!m@user/mar PRIVMSG #música :entonces: cualquier cosa de los 70, en vinilo");
        E($"{T(19, 58)} :nova!nova@user/nova PRIVMSG #música :mar: +1, el vinilo suena distinto");
        E($"{T(20, 3)} :leo!l@user/leo PRIVMSG #música :\u001fdato\u001f: hoy hay concierto en línea a las 23:00");
        E($"{T(20, 10)} :sol!s@user/sol PRIVMSG #música :hoy toca jazz: Kind of Blue de principio a fin 🎷");
        E($"{T(20, 12)} :luna!l@user/luna PRIVMSG #música :\u00033buenísima\u000f elección, sol");
        E($"{T(20, 14)} :leo!l@user/leo PRIVMSG #música :yo estoy con synthwave para programar");
        E($"{T(20, 17)} :ana!a@user/ana PRIVMSG #música :¿alguien tiene una lista para concentrarse?");
        E($"{T(20, 18)} :sol!s@user/sol PRIVMSG #música :ana: lo-fi y lluvia, nunca falla");
        E($"{T(20, 21)} :nova!nova@user/nova PRIVMSG #música :+1 al lo-fi");
        E($"{T(20, 24)} :iris!i@user/iris PRIVMSG #música :yo le sumo ruido blanco y un buen café ☕");
        E($"{T(20, 27)} :kai!k@user/kai PRIVMSG #música :¿alguien va al concierto de las 23:00?");
        E($"{T(20, 29)} :luna!l@user/luna PRIVMSG #música :kai: ¡yo! nos vemos en el chat del concierto");

        E($"{T(20, 20)} :ana!a@user/ana PRIVMSG #general :¿quién viene a la reunión del sábado?");
        E($"{T(20, 49)} :kai!k@user/kai PRIVMSG #ayuda :¿cómo entro a un canal con clave?");
        E($"{T(20, 26)} :luna!l@user/luna PRIVMSG nova :hola 👋 ¿tienes un minuto?");
        E($"{T(20, 27)} :nova!nova@user/nova PRIVMSG luna :claro, dime");
        E($"{T(20, 29)} :luna!l@user/luna PRIVMSG nova :terminé el rediseño de la ventana de chat");
        E($"{T(20, 30)} :luna!l@user/luna PRIVMSG nova :más contraste en los nicks y la hora más tenue");
        E($"{T(20, 33)} :nova!nova@user/nova PRIVMSG luna :suena genial, ¿lo probaste con el acento ámbar?");
        E($"{T(20, 35)} :luna!l@user/luna PRIVMSG nova :sí, y con los cuatro; se ve bien en todos");
        E($"{T(20, 40)} :luna!l@user/luna PRIVMSG nova :¿te paso las capturas del diseño?");

        // Nebula
        var neb = sessions.Sessions[1];
        sessions.ConnectAsync(neb).GetAwaiter().GetResult();
        void N(string l) => demo.Feed("Nebula", l);
        N(":irc.nebula.example.net 001 nova :Welcome to Nebula");
        foreach (var ch in new[] { "#linux", "#retro", "#café" })
            N($":nova!nova@nebula/nova JOIN {ch}");
        N($"{T(20, 30)} :pix!p@h PRIVMSG #retro :encontré mi vieja consola en el ático");

        sessions.Active = ex.FindBuffer("#dev");
        clock.Now = new DateTimeOffset(DateTime.Today.AddHours(20).AddMinutes(51));
        return demo;
    }

    private static (MainWindow Window, Demo Demo) Open(string accent = Green)
    {
        var demo = Build();
        var window = new MainWindow(demo.Sessions, demo.Config, save: _ => { }) { Width = W, Height = H };
        window.Show();
        window.ApplyAccent(accent);
        NoShadows(window);
        window.Prompt.Input.Focus();
        Pump();
        window.Status.ClockText.Text = "20:51";       // the status clock reads the real time
        return (window, demo);
    }

    /// <summary>
    /// The main window at <paramref name="scale"/>: its content is laid out at 1440x900 and scaled up by a layout
    /// transform in a window of the target pixel size, then captured at 1x (a high-dpi RenderTargetBitmap draws some
    /// overlays, like the palette, blank).
    /// </summary>
    private static Bitmap SnapMain(MainWindow window, double scale)
    {
        NoShadows(window);
        if (scale == 1) return Snap(window, new Size(W, H), 1);
        var content = (Control)window.Content!;
        window.Content = null;
        window.Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = content };
        window.MaxWidth = window.MaxHeight = double.PositiveInfinity;
        window.Width = W * scale;
        window.Height = H * scale;
        Pump();
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered");
        if (frame.PixelSize != new PixelSize((int)(W * scale), (int)(H * scale)))
            throw new InvalidOperationException($"unexpected frame size {frame.PixelSize}");
        return frame;
    }

    private static Bitmap Shot(MainWindow window, double scale)
    {
        var bmp = SnapMain(window, scale);
        window.Close();
        return bmp;
    }

    // ---- scenes ----------------------------------------------------------------------------------------------

    private static Bitmap Chat(double scale)
    {
        var (window, _) = Open();
        window.Prompt.SetInput("bob: ya lo estoy revisando");
        return Shot(window, scale);
    }

    private static Bitmap Palette(double scale)
    {
        var (window, _) = Open();
        window.TogglePalette();
        return Shot(window, scale);
    }

    private static Bitmap ChannelList(double scale)
    {
        var (window, demo) = Open();
        window.Prompt.SetInput("/list");
        window.Prompt.Input.Focus();
        SendPrompt(window);
        void E(string l) => demo.Feed("ExampleNet", l);
        E(":irc.example.net 321 nova Channel :Users  Name");
        var channels = new (string Name, int Users, string Topic)[]
        {
            ("#dev", 214, "Desarrollo · revisiones de código y despliegues"),
            ("#general", 187, "Charla general · bienvenidos a ExampleNet"),
            ("#ayuda", 143, "¿Dudas con IRC? pregunta aquí"),
            ("#linux", 129, "Distros, terminal y dotfiles"),
            ("#música", 98, "Lo que suena hoy · comparte tu lista"),
            ("#rust", 91, "Rust en español · el borrow checker es tu amigo"),
            ("#python", 88, "Python · comparte tu código en un paste"),
            ("#diseño", 64, "Tipografía, color e interfaces"),
            ("#café", 57, "Pausa activa ☕"),
            ("#retro", 52, "Consolas y computadoras clásicas"),
            ("#fotografía", 47, "Comparte tus fotos de la semana"),
            ("#juegos", 45, "Partidas, torneos y recomendaciones"),
            ("#ciencia", 39, "Divulgación y papers"),
            ("#cine", 33, "Estrenos y clásicos · sin spoilers"),
            ("#libros", 31, "Club de lectura · este mes: ciencia ficción"),
            ("#seguridad", 29, "Buenas prácticas y CTFs"),
            ("#devops", 26, "CI, contenedores y despliegues"),
            ("#idiomas", 22, "Intercambio de idiomas"),
            ("#cocina", 19, "Recetas y trucos"),
            ("#offtopic", 17, "De todo un poco"),
        };
        foreach (var c in channels) E($":irc.example.net 322 nova {c.Name} {c.Users} :{c.Topic}");
        E(":irc.example.net 323 nova :End of /LIST");
        Pump();
        return Shot(window, scale);
    }

    private static void SendPrompt(MainWindow window)
    {
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        window.KeyRelease(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        Pump();
    }

    private static Bitmap NetworkDialogScene(double scale)
    {
        var (window, _) = Open();
        var main = SnapMain(window, scale);
        window.Close();

        var config = new NetworkConfig
        {
            Nick = "nova", Username = "nova", RealName = "Nova",
            Networks =
            {
                new NetworkEntry
                {
                    Name = "ExampleNet", Host = "irc.example.net", Port = 6697, UseTls = true, UseSasl = true,
                    SaslAccount = "nova", SaslPassword = "demo-password", Autojoin = "#dev #general #música #ayuda",
                    UseProxy = true, ProxyHost = "127.0.0.1", ProxyPort = 9050,
                    AutoConnect = true,
                },
            },
        };
        var dialog = new NetworkDialog(config, config.Networks[0]);
        dialog.Show();
        Pump();
        var size = dialog.ClientSize;
        using var dlg = Snap(dialog, size, scale);
        dialog.Close();

        // The dialog over the dimmed main window, as on screen.
        var canvas = new Canvas { Width = W, Height = H };
        canvas.Children.Add(new Image { Source = Plain(main), Width = W, Height = H, Stretch = Stretch.Fill });
        canvas.Children.Add(new Border { Width = W, Height = H, Background = new SolidColorBrush(Colors.Black, 0.55) });
        var frame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#2E3530")), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Child = new Image { Source = Plain(dlg), Width = size.Width, Height = size.Height, Stretch = Stretch.Fill },
        };
        Canvas.SetLeft(frame, (W - size.Width) / 2 - 1);
        Canvas.SetTop(frame, Math.Max(10, (H - size.Height) / 2 - 1));
        canvas.Children.Add(frame);
        var result = Compose(canvas, new Size(W, H), scale);
        main.Dispose();
        return result;
    }

    private static Bitmap Dcc(double scale)
    {
        var (window, demo) = Open();
        var ex = demo.Sessions.Sessions[0];
        void E(string l) => demo.Feed("ExampleNet", l);
        string T(int h, int m) => Demo.T(h, m);
        E($"{T(20, 41)} :nova!nova@user/nova PRIVMSG luna :¡sí! mándalas por DCC");
        E($"{T(20, 42)} :irc.example.net 311 nova luna l user/luna * :Luna · diseño y frontend");
        E(":irc.example.net 319 nova luna :@#dev #música #diseño");
        E(":irc.example.net 312 nova luna irc.example.net :ExampleNet");
        E(":irc.example.net 671 nova luna :is using a secure connection");
        E(":irc.example.net 330 nova luna luna :is logged in as");
        E(":irc.example.net 318 nova luna :End of /WHOIS list.");
        E($"{T(20, 43)} :luna!l@user/luna PRIVMSG nova :ahí van, son las pantallas nuevas del chat");
        E($"{T(20, 44)} :luna!l@user/luna PRIVMSG nova :\u0001DCC SEND capturas-diseño.zip 3221225985 5000 12993021\u0001");
        E($"{T(20, 45)} :luna!l@user/luna PRIVMSG nova :son 12 MB, avísame si llegan bien 🙏");
        demo.Sessions.Active = ex.FindBuffer("luna");
        Pump();
        try { Directory.Delete(demo.DccFolder, recursive: true); } catch (DirectoryNotFoundException) { }
        return Shot(window, scale);
    }

    private static Bitmap Accents(double scale)
    {
        var (window, demo) = Open(Pink);
        demo.Sessions.Active = demo.Sessions.Sessions[0].FindBuffer("#música");
        Pump();
        return Shot(window, scale);
    }

    private static Bitmap Search(double scale)
    {
        var (window, _) = Open(Blue);
        window.RunShortcut(SexyIRC.App.Presentation.ShortcutAction.Search);
        window.View.Search.SetTerm("nova");
        return Shot(window, scale);
    }
}
