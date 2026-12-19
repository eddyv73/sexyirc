using System.Globalization;
using Avalonia.Input.Platform;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.App.Presentation;
using SexyIRC.App.Views;
using SexyIRC.Core.Irc;

// Headless GUI smoke test: initialises Avalonia without a display, builds the main window over a SessionManager with
// fake networks fed with real IRC lines (history replay, a mention, joins), and checks what it shows. Prints OK.
// Rendering uses Skia (the headless stub drawing cannot load the embedded IBM Plex Mono); with "--shot <file.png>"
// the rendered frame is saved (to compare with the mockup).
// "--readme <screenshots dir> <frames dir>" renders the README screenshots and the animation frames instead.

string? shot = args.Length >= 2 && args[0] == "--shot" ? args[1] : null;

try
{
    AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .SetupWithoutStarting();

    if (args is ["--readme", var screenshots, var frames])
    {
        ReadmeAssets.Render(screenshots, frames);
        return;
    }
    if (args is ["--appstore", var appStoreDir]) { AppStoreAssets.Render(appStoreDir); return; }
    if (args is ["--journey", var journeyDir])
    {
        Journey.Run(journeyDir);
        return;
    }

    var demo = Demo.Build(phase1Events: true);
    var launched = new List<Uri>();
    var window = new MainWindow(demo.Sessions, demo.Config, save: _ => { }, launcher: new RecordingLauncher(launched));
    window.Show();
    window.Tree.SetCollapsed(demo.Sessions.Sessions[1], true);
    Dispatcher.UIThread.RunJobs();

    Check(window.Title == "SexyIRC", "window title");
    Check(window.Width == 1280 && window.Height == 800 && window.MinWidth == 900 && window.MinHeight == 560, "window size");
    Check(window.Icon is not null, "window icon");
    var rows = (System.Collections.IEnumerable)window.View.LinesList.ItemsSource!;
    var list = rows.Cast<BufferRow>().ToList();
    Check(list.OfType<HistoryHeaderRow>().Count() == 1, "history separator");
    Check(list.OfType<LiveRow>().Count() == 1, "live separator");
    Check(list.OfType<LineRow>().Any(r => r.Line.IsMention), "mention line");
    Check(list.OfType<LineRow>().Any(r => r.Line.Kind == LineKind.Join), "join event");
    Check(window.Tree.Rows.Children.Count >= 10, "tree rows");
    Check(window.Nicks.IsVisible, "nick list visible");
    Check(window.Status.Tabs.Children.Count == 6, "status bar buffers");
    Check(window.Status.LagText.Text == "lag 12ms", $"lag text ({window.Status.LagText.Text})");
    Console.WriteLine($"OK: '{window.Title}' built headless ({window.Width}x{window.Height}) with " +
                      $"{demo.Sessions.Sessions.Count} networks, {list.Count} rows in {demo.Sessions.Active?.Name}.");

    if (shot is not null)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(shot))!);
        frame.Save(shot);
        Console.WriteLine($"OK: frame saved to {shot}");
    }

    NetworkDialogs(window, shot);
    Shortcuts(window, demo, shot);

    // [marcar leído] folds the history into one row.
    demo.Sessions.Active!.MarkHistoryRead();
    Dispatcher.UIThread.RunJobs();
    var folded = ((System.Collections.IEnumerable)window.View.LinesList.ItemsSource!).Cast<BufferRow>().ToList();
    Check(folded.OfType<HistoryCollapsedRow>().Count() == 1 && !folded.OfType<HistoryHeaderRow>().Any(), "history folded");
    if (shot is not null)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        string foldedShot = Path.ChangeExtension(shot, null) + "-folded.png";
        window.CaptureRenderedFrame()?.Save(foldedShot);
        Console.WriteLine($"OK: frame saved to {foldedShot}");
    }
    // A netsplit in a big channel: hundreds of membership changes, one nick-list rebuild.
    int before = window.Nicks.RefreshCount;
    for (int i = 0; i < 300; i++) demo.Homelab($":user{i}!u@split.example JOIN #lobby");
    for (int i = 0; i < 300; i++) demo.Homelab($":user{i}!u@split.example QUIT :*.net *.split");
    Dispatcher.UIThread.RunJobs();
    Check(window.Nicks.RefreshCount - before == 1, $"nick list rebuilt once for a netsplit ({window.Nicks.RefreshCount - before})");
    Check(window.Nicks.CountText.Text == "nicks [4]", "nick count after netsplit");

    // "Eliminar" asks first.
    var confirm = new SexyIRC.App.Views.ConfirmDialog(UiText.RemoveNetworkQuestion("homelab"), "eliminar");
    Check(confirm.MessageText.Text!.Contains("contraseñas", StringComparison.Ordinal) && confirm.ConfirmText.Text == "[eliminar]",
        "remove confirmation");
    Console.WriteLine("OK: netsplit coalesced; remove confirmation built.");

    // Last, because activating #dev marks it read and the palette check above expects it unread.
    Phase1Checks(window, demo);
    Phase2Checks(window, demo);
    Phase3Checks(window, demo, launched);
    Phase4Checks(window, demo);

    HalloyFirstStart(shot);
    LocalLogCheck();
    ComfortChecks(window, demo);
    NickPromptCheck(shot);
    TermsAndReportCheck(shot);

    Console.WriteLine("OK");
}
catch (Exception ex)
{
    Console.WriteLine("FAIL: " + ex);
    Environment.ExitCode = 1;
}

// Phase 3: mIRC colours, links, /list, /banlist, presets, /connect (each task adds its check here).
static void Phase3Checks(MainWindow window, Demo demo, List<Uri> launched)
{
    MircColorsCheck(window, demo);
    LinksCheck(window, demo, launched);
    ChannelListCheck(window, demo);
    BanListCheck(window, demo);
    ConnectCheck(window, demo);
}

// Phase 4: SOCKS5, DCC, scripts (each task adds its check here).
static void Phase4Checks(MainWindow window, Demo demo)
{
    DccOfferCheck(window, demo);
    NetworkListCheck(window, demo);
    NickMenuCheck(window, demo);
}

// Right click on a nick opens the nick menu; "whois" sends WHOIS, "abrir privado" opens a query.
static void NickMenuCheck(MainWindow window, Demo demo)
{
    var homelab = demo.Sessions.Sessions[0];
    demo.Sessions.Active = homelab.Buffers.First(b => b.Name == "#lobby");
    Dispatcher.UIThread.RunJobs();
    var list = window.Nicks.NicksList;
    var rows = ((IEnumerable<SexyIRC.App.Presentation.NickRow>)list.ItemsSource!).ToList();
    int index = rows.FindIndex(r => !r.IsSelf);
    Check(index >= 0, "a nick other than ours in #lobby");
    var nick = rows[index].Nick;
    list.ScrollIntoView(index);
    Dispatcher.UIThread.RunJobs();
    var item = list.ContainerFromIndex(index)!;
    item.RaiseEvent(new Avalonia.Controls.ContextRequestedEventArgs { RoutedEvent = Avalonia.Controls.Control.ContextRequestedEvent, Source = item });
    Dispatcher.UIThread.RunJobs();
    var menu = window.Nicks.LastMenu;
    Check(menu is { IsOpen: true }, "right click on a nick opens its menu");
    var items = menu!.Items.OfType<Avalonia.Controls.MenuItem>().ToList();
    Check(items[0].Header as string == nick, $"menu headed by the nick ({items[0].Header})");
    items.First(i => i.Header as string == "whois").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
    Dispatcher.UIThread.RunJobs();
    Check(demo.HomelabSent[^1].StartsWith($"WHOIS {nick}", StringComparison.Ordinal), $"whois sends WHOIS ({demo.HomelabSent[^1]})");
    items.First(i => i.Header as string == "abrir privado").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
    Dispatcher.UIThread.RunJobs();
    Check(demo.Sessions.Active?.Name == nick, $"abrir privado opens the query ({demo.Sessions.Active?.Name})");
    menu.Close();
    Dispatcher.UIThread.RunJobs();
    Console.WriteLine("OK: nick menu.");
}

// ⌘S / Alt+S opens the network list: one row per network, the selected one's buttons and autoconnect, Esc closes it.
static void NetworkListCheck(MainWindow window, Demo demo)
{
    Press(window, Key.S, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Alt);
    var list = window.NetworkList;
    Check(list is { IsVisible: true }, "network list opens with the shortcut");
    var box = list!.List;
    Check(box.ItemCount == demo.Sessions.Sessions.Count, "one row per network");
    box.SelectedIndex = 0;
    Dispatcher.UIThread.RunJobs();
    var s = demo.Sessions.Sessions[0];
    Check(list.EditButton.IsEnabled, "editar enabled with a network selected");
    Check(list.DisconnectButton.IsEnabled == s.OffersDisconnect, "desconectar follows the network");
    var auto = list.AutoConnectCheck;
    bool before = s.Entry.AutoConnect;
    Check(auto.IsChecked == before, "autoconnect shows the network's mark");
    auto.IsChecked = !before;
    Check(s.Entry.AutoConnect == !before, "autoconnect toggles the network's mark");
    auto.IsChecked = before;
    window.OpenNetworkList();
    Check(ReferenceEquals(window.NetworkList, list), "opening again reuses the open list");
    // Headless input goes to the main window only: raise Esc on the focused list box, as a key press there would.
    box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = box });
    Dispatcher.UIThread.RunJobs();
    Check(window.NetworkList is null, "Esc closes the network list");
    Console.WriteLine("OK: network list.");
}

// A DCC offer shows [aceptar] [rechazar] (two actions, no "copiar enlace"); a click on [rechazar] drops it.
static void DccOfferCheck(MainWindow window, Demo demo)
{
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    var homelab = demo.Sessions.Sessions[0];
    demo.Homelab($":bob!b@h PRIVMSG {homelab.Nick} :\u0001DCC SEND foto.png 3221225985 5000 1234\u0001");   // nova_ by now
    var bob = homelab.FindBuffer("bob")!;
    demo.Sessions.Active = bob;
    Pump();
    var list = window.View.LinesList;
    list.ScrollIntoView(list.ItemCount - 1);
    Pump();
    const string offer = "dcc: bob ofrece foto.png (1.2 KB) · [aceptar] [rechazar]";
    var view = list.GetVisualDescendants().OfType<BufferLineView>().Single(v => v.Line?.Text == offer);
    var actions = view.Links.Where(l => l.Kind == LinkKind.Action).ToList();
    Check(actions.Count == 2 && view.Links.Count == 2, $"dcc offer has two actions ({view.Links.Count} links)");
    var reject = actions.Single(l => l.Target == nameof(LineAction.DccReject));
    var at = view.TranslatePoint(view.PointOfChar(reject.Start + 1)!.Value, window)!.Value;
    window.MouseDown(at, MouseButton.Right);
    window.MouseUp(at, MouseButton.Right);
    Pump();
    var menu = list.ContextMenu!;
    if (!menu.IsOpen) menu.Open(list);
    Pump();
    var copyLink = menu.Items.OfType<Avalonia.Controls.MenuItem>().Single(i => i.Header as string == "copiar enlace");
    Check(!copyLink.IsVisible, "no 'copiar enlace' on [rechazar]");
    menu.Close();
    Pump();
    System.Threading.Thread.Sleep(600);           // the next press is not a second click
    window.MouseDown(at, MouseButton.Left);
    window.MouseUp(at, MouseButton.Left);
    Pump();
    Check(bob.Lines[^1].Text == "dcc: rechazaste foto.png de bob", $"click on [rechazar] ({bob.Lines[^1].Text})");
    Check(demo.HomelabSent.All(l => !l.Contains("DCC", StringComparison.Ordinal)), "nothing sent for a rejected offer");
    Console.WriteLine("OK: dcc offer [aceptar] [rechazar].");
}

// /list opens the panel; 5000 replies rebuild it a few times, not per line; sorted by users, filtered by topic;
// Enter joins the selection and closes, Esc closes. Enter/Esc go to the window, wherever the focus is.
static void ChannelListCheck(MainWindow window, Demo demo)
{
    var homelab = demo.Sessions.Sessions[0];
    demo.Sessions.Active = homelab.ServerBuffer;
    window.Prompt.SetInput("/list");
    Press(window, Key.Enter);
    Dispatcher.UIThread.RunJobs();
    Check(window.Channels.IsOpen && demo.HomelabSent[^1] == "LIST", $"/list opens the panel ({demo.HomelabSent[^1]})");
    Check(window.Channels.IsOpen, "panel open before sending keys");     // Enter/Esc van a la ventana, no al foco
    demo.Homelab(":srv 321 nova Channel :Users  Name");
    // While it loads, a redraw keeps where the user scrolled to (it does not jump back to the selected row).
    void PumpRender()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    for (int i = 0; i < 300; i++) demo.Homelab($":srv 322 nova #s{i} 1 :tema");
    window.Channels.Filter = "s";                   // a filter change draws at once (no throttle timer)
    window.Channels.Filter = "";
    PumpRender();
    PumpRender();                                    // its layout (and scroll to the first row) done
    var rowsScroll = window.Channels.Rows.GetVisualDescendants().OfType<Avalonia.Controls.ScrollViewer>().First();
    rowsScroll.Offset = new Vector(0, 2000);
    PumpRender();
    double scrolled = rowsScroll.Offset.Y;
    System.Threading.Thread.Sleep(150);             // past the throttle: the next row redraws at once
    demo.Homelab(":srv 322 nova #s300 1 :tema");
    PumpRender();
    Check(scrolled > 0 && rowsScroll.Offset.Y == scrolled && window.Channels.Shown.Count == 301,
        $"a redraw while loading keeps the scroll ({scrolled} → {rowsScroll.Offset.Y}, {window.Channels.Shown.Count})");
    int before = window.Channels.RefreshCount;
    for (int i = 0; i < 5000; i++) demo.Homelab($":srv 322 nova #c{i} {i % 50} :tema {i}");
    demo.Homelab(":srv 322 nova #lobby 99 :[+nt] bienvenidos");
    demo.Homelab(":srv 323 nova :End of /LIST");
    Dispatcher.UIThread.RunJobs();
    Check(window.Channels.RefreshCount - before <= 3, $"list rebuilt a few times, not per line ({window.Channels.RefreshCount - before})");
    Check(window.Channels.Shown[0].Name == "#lobby", $"sorted by users ({window.Channels.Shown[0].Name})");
    Check(window.Channels.HeaderText.Text!.Contains("5302 canales", StringComparison.Ordinal), $"header count ({window.Channels.HeaderText.Text})");
    window.Channels.Filter = "bienv";
    Dispatcher.UIThread.RunJobs();
    Check(window.Channels.Shown.Count == 1, $"filter by topic ({window.Channels.Shown.Count})");
    Press(window, Key.Enter);
    Dispatcher.UIThread.RunJobs();
    Check(!window.Channels.IsOpen && demo.Sessions.Active?.Name == "#lobby", "Enter joins and closes");
    window.Prompt.SetInput("/list");
    Press(window, Key.Enter);
    Press(window, Key.Escape);
    Check(!window.Channels.IsOpen, "Esc closes the channel list");
    // A click outside it (on the prompt) closes it, so Enter then sends what is typed instead of joining.
    window.Prompt.SetInput("/list");
    Press(window, Key.Enter);
    Dispatcher.UIThread.RunJobs();
    var promptBox = window.Prompt;
    var promptAt = promptBox.TranslatePoint(new Point(promptBox.Bounds.Width / 2, promptBox.Bounds.Height / 2), window)!.Value;
    window.MouseDown(promptAt, MouseButton.Left);
    window.MouseUp(promptAt, MouseButton.Left);
    Dispatcher.UIThread.RunJobs();
    Check(!window.Channels.IsOpen, "a click on the prompt closes the channel list");
    Console.WriteLine("OK: channel list.");
}

// /banlist opens the panel and asks for the bans; [quitar] shows only once nova is op, sends MODE -b, and Esc closes.
static void BanListCheck(MainWindow window, Demo demo)
{
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    var homelab = demo.Sessions.Sessions[0];
    demo.Sessions.Active = homelab.Buffers.First(b => b.Name == "#lobby");
    window.Prompt.SetInput("/banlist");
    Press(window, Key.Enter);
    Pump();
    Check(demo.HomelabSent[^1] == "MODE #lobby +b" && window.Bans.IsOpen, $"/banlist opens the panel ({demo.HomelabSent[^1]})");
    demo.Homelab(":srv 367 nova #lobby *!*@x alice 1764250000");
    demo.Homelab(":srv 368 nova #lobby :End of channel ban list");
    Pump();
    Check(!window.Bans.HeaderText.Text!.Contains("cargando", StringComparison.Ordinal), $"ban list loaded ({window.Bans.HeaderText.Text})");
    Check(window.Bans.RemoveButtons.Count == 0, $"no [quitar] without ops ({window.Bans.RemoveButtons.Count})");
    demo.Homelab($":alice!a@h MODE #lobby +o {homelab.Nick}");
    Pump();
    Check(window.Bans.RemoveButtons.Count == 1, $"[quitar] once op ({window.Bans.RemoveButtons.Count})");
    window.Bans.RemoveButtons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Check(demo.HomelabSent[^1] == "MODE #lobby -b *!*@x", $"[quitar] sends MODE -b ({demo.HomelabSent[^1]})");
    demo.Homelab(":nova!k@pi.local MODE #lobby -b *!*@x");
    demo.Homelab($":alice!a@h MODE #lobby -o {homelab.Nick}");
    Pump();
    Press(window, Key.Escape);
    Check(!window.Bans.IsOpen, "Esc closes the ban list");
    Console.WriteLine("OK: ban list.");
}

// /connect opens an unsaved network with its offer line; a single click on [guardar red] saves it.
static void ConnectCheck(MainWindow window, Demo demo)
{
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    var list = window.View.LinesList;
    demo.Sessions.Active = demo.Sessions.Sessions[0].ServerBuffer;
    window.Prompt.SetInput("/connect irc.homelab.example -tls");
    Press(window, Key.Enter);
    Pump();
    var s = demo.Sessions.Sessions.FirstOrDefault(x => x.Entry.Name == "irc.homelab.example");
    Check(s is not null && !s.IsSaved && ReferenceEquals(demo.Sessions.Active, s.ServerBuffer), "/connect opens an unsaved network");
    Check(!demo.Config.Networks.Any(n => n.Name == "irc.homelab.example"), "unsaved network is not in the config");
    list.ScrollIntoView(list.ItemCount - 1);
    Pump();
    const string offer = "red sin guardar · [guardar red]";
    var view = list.GetVisualDescendants().OfType<BufferLineView>().Single(v => v.Line?.Text == offer);
    var link = view.Links.Single(l => l.Kind == LinkKind.Action);
    var at = view.TranslatePoint(view.PointOfChar(link.Start)!.Value, window)!.Value;
    // Right click on it: an action, not a link to copy.
    window.MouseDown(at, MouseButton.Right);
    window.MouseUp(at, MouseButton.Right);
    Pump();
    var menu = list.ContextMenu!;
    if (!menu.IsOpen) menu.Open(list);
    Pump();
    var copyLink = menu.Items.OfType<Avalonia.Controls.MenuItem>().Single(i => i.Header as string == "copiar enlace");
    Check(!copyLink.IsVisible, "no 'copiar enlace' on [guardar red]");
    menu.Close();
    Pump();
    System.Threading.Thread.Sleep(600);           // the next press is not a second click
    window.MouseDown(at, MouseButton.Left);
    window.MouseUp(at, MouseButton.Left);
    Pump();
    Check(demo.Config.Networks.Any(n => n.Name == "irc.homelab.example") && s!.IsSaved, "click on [guardar red] saves the network");
    Check(s!.ServerBuffer.Lines[^1].Text == "red guardada", $"last line ({s.ServerBuffer.Lines[^1].Text})");
    demo.Sessions.RemoveNetworkAsync(s).GetAwaiter().GetResult();
    demo.Sessions.Active = demo.Sessions.Sessions[0].ServerBuffer;
    Console.WriteLine("OK: /connect and [guardar red].");
}

// A click on a URL opens it (through the recording launcher), a drag from it selects instead, the pointer over it
// underlines it, a click on #dev joins and opens it, and "copiar enlace" copies the right-clicked URL.
static void LinksCheck(MainWindow window, Demo demo, List<Uri> launched)
{
    var list = window.View.LinesList;
    var lobby = demo.Sessions.Sessions[0].Buffers.First(b => b.Name == "#lobby");
    demo.Sessions.Active = lobby;
    demo.Homelab(":alice!a@h PRIVMSG #lobby :mira https://example.org/x y #dev");
    const string text = "mira https://example.org/x y #dev";
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    Pump();
    list.ScrollIntoView(list.ItemCount - 1);
    Pump();
    BufferLineView View() => list.GetVisualDescendants().OfType<BufferLineView>().Single(v => v.Line?.Text == text);
    Point At(LinkKind kind)
    {
        var view = View();
        var link = view.Links.Single(l => l.Kind == kind);
        var p = view.PointOfChar(link.Start) ?? throw new InvalidOperationException($"no point for {kind}");
        return view.TranslatePoint(p, window)!.Value;
    }
    Check(View().Links.Select(l => l.Kind).SequenceEqual([LinkKind.Url, LinkKind.Channel]), "links found in the line");
    var url = At(LinkKind.Url);
    Check(View().LinkAt(window.TranslatePoint(url, View())!.Value)?.Kind == LinkKind.Url, "LinkAt finds the URL");

    // A single click opens it (first: a drag right after a click at the same point may arrive as a double click).
    window.MouseDown(url, MouseButton.Left);
    window.MouseUp(url, MouseButton.Left);
    Pump();
    Check(launched.Select(u => u.AbsoluteUri).SequenceEqual(["https://example.org/x"]) && !window.View.HasSelection,
        $"click on a URL opens it ({string.Join(", ", launched)}, {window.View.HasSelection})");

    // 2 px across a selection boundary (the caret moves at the middle of a character) is still a click: it opens
    // and the one-character selection is dropped.
    {
        var view = View();
        var link = view.Links.Single(l => l.Kind == LinkKind.Url);
        var (edge, y) = view.PointOfChar(link.Start + 1)!.Value;
        var before = view.TranslatePoint(new Point(edge - 1, y), window)!.Value;
        var after = view.TranslatePoint(new Point(edge + 1, y), window)!.Value;
        Pump();                                   // the next press is not taken as the second click of the one above
        System.Threading.Thread.Sleep(600);
        window.MouseDown(before, MouseButton.Left);
        window.MouseMove(after, RawInputModifiers.LeftMouseButton);
        bool crossed = window.View.HasSelection;
        window.MouseUp(after, MouseButton.Left);
        Pump();
        Check(crossed && launched.Count == 2 && !window.View.HasSelection,
            $"a 2 px move across a character is a click ({crossed}, {launched.Count}, {window.View.HasSelection})");
    }

    // A drag that starts on the URL selects and opens nothing.
    var end = new Point(url.X + 60, url.Y);
    window.MouseDown(url, MouseButton.Left);
    window.MouseMove(end, RawInputModifiers.LeftMouseButton);
    window.MouseUp(end, MouseButton.Left);
    Pump();
    Check(window.View.HasSelection && launched.Count == 2, $"drag from a URL selects ({window.View.HasSelection}, {launched.Count})");

    // The pointer over it, no button: underlined.
    window.MouseMove(At(LinkKind.Url));
    Pump();
    Check(View().HoverLink?.Kind == LinkKind.Url, "hovered URL underlined");

    // Right click: "copiar enlace" copies the URL.
    var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)!.Clipboard!;
    clipboard.SetTextAsync("").GetAwaiter().GetResult();
    url = At(LinkKind.Url);
    window.MouseDown(url, MouseButton.Right);
    window.MouseUp(url, MouseButton.Right);
    Pump();
    var menu = list.ContextMenu!;
    if (!menu.IsOpen) menu.Open(list);
    Pump();
    var copyLink = menu.Items.OfType<Avalonia.Controls.MenuItem>().SingleOrDefault(i => i.Header as string == "copiar enlace");
    Check(copyLink is { IsVisible: true }, "context menu 'copiar enlace' on a URL");
    copyLink!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
    menu.Close();
    string copied = "";
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (copied.Length == 0 && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
    }
    Check(copied == "https://example.org/x", $"copiar enlace copied the URL ({copied})");

    // A click on #dev (we were kicked out of it): JOIN, and it is the active buffer.
    var dev = At(LinkKind.Channel);
    window.MouseDown(dev, MouseButton.Left);
    window.MouseUp(dev, MouseButton.Left);
    Pump();
    Check(demo.Sessions.Active?.Name == "#dev" && demo.HomelabSent[^1] == "JOIN #dev",
        $"click on #dev joins and opens it ({demo.Sessions.Active?.Name}, {demo.HomelabSent[^1]})");
    demo.Homelab(":nova!k@pi.local JOIN #dev");
    demo.Sessions.Active = lobby;
    Pump();
    Console.WriteLine("OK: links.");
}

static void MircColorsCheck(MainWindow window, Demo demo)
{
    var lobby = demo.Sessions.Sessions[0].Buffers.First(b => b.Name == "#lobby");
    demo.Sessions.Active = lobby;
    demo.Homelab(":alice!a@h PRIVMSG #lobby :\u00034rojo\u0003 \u0002negrita\u0002 \u001Fsubrayado");
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    Pump();
    BufferLineView View()
    {
        // The toggle notices add lines below the coloured one: bring it back into view before looking for it.
        var rows = window.View.LinesList.ItemsSource!.Cast<object>().ToList();
        window.View.LinesList.ScrollIntoView(rows.FindIndex(r => r is LineRow { Line.Text: "rojo negrita subrayado" }));
        Pump();
        return Find();
    }
    BufferLineView Find() => window.View.LinesList.GetVisualDescendants().OfType<BufferLineView>()
        .Single(v => v.Line?.Text == "rojo negrita subrayado");
    window.View.LinesList.ScrollIntoView(window.View.LinesList.ItemCount - 1);
    Pump();
    Check(View().FormattedRuns == 3, $"three formatted runs ({View().FormattedRuns})");
    window.Palette.Open();
    window.Palette.SetQuery("colores mIRC");
    Pump();
    window.Palette.RunSelected();
    Pump();
    Check(!demo.Config.MircColors && View().FormattedRuns == 0, $"colores mIRC: quitar removes formatting ({demo.Config.MircColors}, {View().FormattedRuns})");
    window.Palette.Open();
    window.Palette.SetQuery("colores mIRC");
    Pump();
    window.Palette.RunSelected();
    Pump();
    Check(demo.Config.MircColors && View().FormattedRuns == 3, "colores mIRC: mostrar brings it back");
}

// Phase 2: ⌘J / Alt+A jumps to the oldest unread query or mention, then channels; nothing to jump to does nothing.
static void Phase2Checks(MainWindow window, Demo demo)
{
    var sessions = demo.Sessions;
    var lobby = sessions.Sessions[0].Buffers.First(b => b.Name == "#lobby");
    sessions.Active = lobby;
    // Drain whatever activity the demo left unread, so only carol's message is pending below.
    while (ActivityJump.Next(sessions) is { } pending) sessions.Active = pending;
    Check(ActivityJump.Next(sessions) is null, "activity drained");
    sessions.Active = lobby;
    Dispatcher.UIThread.RunJobs();

    demo.Homelab(":carol!u@h PRIVMSG nova :hola");
    Dispatcher.UIThread.RunJobs();
    window.MacShortcuts = false;
    Press(window, Key.A, RawInputModifiers.Alt);
    Check(sessions.Active is { Kind: BufferKind.Query, Name: "carol" }, $"Alt+A jumps to carol ({sessions.Active?.Name})");
    Press(window, Key.A, RawInputModifiers.Alt);
    Check(sessions.Active is { Name: "carol" }, $"Alt+A without activity stays ({sessions.Active?.Name})");
    window.MacShortcuts = OperatingSystem.IsMacOS();
    sessions.Active = lobby;
    Dispatcher.UIThread.RunJobs();
    Console.WriteLine("OK: phase 2 checks (jump to activity).");

    // Paste: two lines go out as separate messages (the first at once), a single line is inserted in the prompt.
    var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)!.Clipboard!;
    window.Prompt.FocusInput();
    clipboard.SetTextAsync("uno\ndos").GetAwaiter().GetResult();
    window.Prompt.Input.Paste();
    Dispatcher.UIThread.RunJobs();
    Check(demo.HomelabSent.Contains("PRIVMSG #lobby :uno"), "pasted first line sent");
    Check(!demo.HomelabSent.Contains("PRIVMSG #lobby :dos"), "second line waits");
    demo.AdvanceTimers(PasteQueue.Interval);
    Dispatcher.UIThread.RunJobs();
    Check(demo.HomelabSent.Contains("PRIVMSG #lobby :dos"), "pasted second line sent after 500 ms");
    clipboard.SetTextAsync("hola").GetAwaiter().GetResult();
    window.Prompt.Input.Paste();
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (!window.Prompt.InputText.EndsWith("hola", StringComparison.Ordinal) && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        System.Threading.Thread.Sleep(10);
    }
    Check(window.Prompt.InputText.EndsWith("hola", StringComparison.Ordinal), $"pasted single line inserted ({window.Prompt.InputText})");
    window.Prompt.SetInput("");
    Console.WriteLine("OK: paste (lines sent, single line inserted).");

    SelectAndCopy(window, demo, clipboard);
    ResizablePanes(window, demo);
    TreeInPlace(window, demo);      // last: the NICK changes Demo's shared identity
}

// Unread counts and a nick change refill the tree's rows in place: the open network menu stays open; a join adds one row.
static void TreeInPlace(MainWindow window, Demo demo)
{
    var sessions = demo.Sessions;
    var homelab = sessions.Sessions[0];
    sessions.Active = homelab.Buffers.First(b => b.Name == "#lobby");
    Dispatcher.UIThread.RunJobs();
    var row = (Avalonia.Controls.Border)window.Tree.Rows.Children[0];
    int created = window.Tree.RowsCreated;
    var menu = row.ContextMenu!;
    menu.Open(row);
    Dispatcher.UIThread.RunJobs();
    Check(menu.IsOpen, "network menu open");

    var random = homelab.Buffers.First(b => b.Name == "#random");      // not the active one: its unread count moves
    int unread = random.Unread;
    demo.Homelab(":alice!a@h PRIVMSG #random :¿alguien?");
    Check(random.Unread != unread, $"#random unread changed ({unread} -> {random.Unread})");
    demo.Homelab($":{homelab.Nick}!k@pi.local NICK nova_");
    Dispatcher.UIThread.RunJobs();
    Check(homelab.Nick == "nova_", $"own nick changed ({homelab.Nick})");
    Check(ReferenceEquals(window.Tree.Rows.Children[0], row), "homelab row kept");
    Check(menu.IsOpen, "network menu still open after the update");
    Check(window.Tree.RowsCreated == created, $"no rows created ({window.Tree.RowsCreated - created})");
    menu.Close();
    Dispatcher.UIThread.RunJobs();

    demo.Homelab(":nova_!k@pi.local JOIN #nuevo");
    Dispatcher.UIThread.RunJobs();
    Check(homelab.Buffers.Any(b => b.Name == "#nuevo"), $"#nuevo joined ({string.Join(",", homelab.Buffers.Select(b => b.Name))})");
    Check(window.Tree.RowsCreated == created + 1, $"one row created for #nuevo ({window.Tree.RowsCreated - created})");

    // Closing a buffer removes its row; the menu open on a later row (the next network) stays open.
    var other = window.Tree.Rows.Children.OfType<Avalonia.Controls.Border>().Last(r => r.ContextMenu is not null);
    Check(!ReferenceEquals(other, row), "a second network row exists");
    var otherMenu = other.ContextMenu!;
    otherMenu.Open(other);
    Dispatcher.UIThread.RunJobs();
    Check(otherMenu.IsOpen, "second network menu open");
    int rows = window.Tree.Rows.Children.Count;
    var nuevo = homelab.Buffers.First(b => b.Name == "#nuevo");
    Check(homelab.CloseBuffer(nuevo), "#nuevo closed");
    Dispatcher.UIThread.RunJobs();
    Check(window.Tree.Rows.Children.Count == rows - 1, $"#nuevo row gone ({rows} -> {window.Tree.Rows.Children.Count})");
    Check(ReferenceEquals(window.Tree.Rows.Children.OfType<Avalonia.Controls.Border>().Last(r => r.ContextMenu is not null), other), "second network row kept");
    Check(otherMenu.IsOpen, "second network menu still open after a row was removed before it");
    otherMenu.Close();
    Dispatcher.UIThread.RunJobs();
    Console.WriteLine("OK: tree updated in place, context menu kept open.");
}

// Dragging the borders of the tree and the nick list resizes them within the limits and saves the width on release.
static void ResizablePanes(MainWindow window, Demo demo)
{
    window.Tree.Width = 260;
    window.Nicks.Width = 176;
    Dispatcher.UIThread.RunJobs();
    Check(window.Nicks.IsVisible, "nick list visible for the resize check");

    // The mouse position is in window coordinates; the grip moves with the border, so a drift would show.
    void Drag(ResizeGrip grip, double dx)
    {
        var start = grip.TranslatePoint(new Point(2, 100), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        const int steps = 5;
        for (int i = 1; i <= steps; i++)
        {
            window.MouseMove(new Point(start.X + dx * i / steps, start.Y), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
        }
        window.MouseUp(new Point(start.X + dx, start.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    Drag(window.Tree.Grip, 100);
    Check(window.Tree.Width == 360, $"tree dragged to 360 ({window.Tree.Width})");
    Check(demo.Config.TreeWidth == 360, $"tree width saved ({demo.Config.TreeWidth})");
    Drag(window.Tree.Grip, 400);
    double max = PaneWidths.EffectiveMax(PaneWidths.Tree, window.Bounds.Width, window.Nicks.Width);
    Check(window.Tree.Width == max, $"tree stops at the effective maximum {max} ({window.Tree.Width})");
    window.Tree.Grip.Reset();
    Dispatcher.UIThread.RunJobs();
    Check(window.Tree.Width == 260 && demo.Config.TreeWidth == 260, $"tree reset to 260 ({window.Tree.Width})");

    Drag(window.Nicks.Grip, -50);
    Check(window.Nicks.Width == 226, $"nick list dragged to 226 ({window.Nicks.Width})");
    Check(demo.Config.NicksWidth == 226, $"nicks width saved ({demo.Config.NicksWidth})");
    window.Nicks.Grip.Reset();
    Dispatcher.UIThread.RunJobs();
    Check(window.Nicks.Width == 176 && demo.Config.NicksWidth == 176, $"nick list reset to 176 ({window.Nicks.Width})");
    Console.WriteLine("OK: resizable panes.");
}

// A drag from one message line to the next and ⌘C copy both as "HH:MM <nick> texto" lines; a double click selects a word.
static void SelectAndCopy(MainWindow window, Demo demo, Avalonia.Input.Platform.IClipboard clipboard)
{
    var list = window.View.LinesList;
    // The netsplit check left #lobby ending in quits: two messages to select at the end.
    demo.Homelab(":alice!a@h PRIVMSG #lobby :listo el historial");
    demo.Homelab(":bob!b@h PRIVMSG #lobby :buenas a todos");
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    Pump();
    list.ScrollIntoView(list.ItemCount - 1);      // the search check above stopped following the end
    Pump();
    var views = list.GetVisualDescendants().OfType<BufferLineView>()
        .Where(v => v.Line is { Kind: LineKind.Message } && v.IsEffectivelyVisible
                    && v.TranslatePoint(default, list) is { } top && top.Y >= 0 && top.Y + v.Bounds.Height <= list.Bounds.Height)
        .OrderBy(v => v.TranslatePoint(default, list)!.Value.Y)
        .ToList();
    Check(views.Count >= 2, $"two message lines on screen ({views.Count})");
    // Inside the text column (18 px padding, then the 44 | 8 | 84 | 8 | 14 | 8 grid).
    Point TextPoint(BufferLineView v) => v.TranslatePoint(new Point(190, 11), window)!.Value;
    var from = TextPoint(views[^2]);
    var to = TextPoint(views[^1]);
    window.MouseDown(from, MouseButton.Left);
    window.MouseMove(to, RawInputModifiers.LeftMouseButton);
    window.MouseUp(to, MouseButton.Left);
    Dispatcher.UIThread.RunJobs();
    Check(window.View.HasSelection, "drag selected text");

    clipboard.SetTextAsync("").GetAwaiter().GetResult();
    window.MacShortcuts = true;
    Press(window, Key.C, RawInputModifiers.Meta);
    window.MacShortcuts = OperatingSystem.IsMacOS();
    string copied = "";
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (copied.Length == 0 && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
    }
    var copiedLines = copied.Split(Environment.NewLine);
    Check(copiedLines.Length >= 2, $"⌘C copied two lines ({copied})");
    Check(copiedLines.All(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d\d:\d\d ") && !l.Contains('│')), $"copied lines formatted ({copied})");

    // Text selected in the search field wins over the buffer selection: Ctrl+C copies the field's text, not the lines.
    window.View.OpenSearch();
    window.View.Search.SetTerm("sondeo");
    window.View.Search.Field.Focus();
    window.View.Search.Field.SelectAll();
    Dispatcher.UIThread.RunJobs();
    Check(window.View.HasSelection, "buffer selection kept while the search field is selected");
    Check(ReferenceEquals(window.FocusManager?.GetFocusedElement(), window.View.Search.Field), "search field focused");
    clipboard.SetTextAsync("").GetAwaiter().GetResult();
    window.MacShortcuts = false;
    Press(window, Key.C, RawInputModifiers.Control);
    window.MacShortcuts = OperatingSystem.IsMacOS();
    deadline = DateTime.UtcNow.AddSeconds(2);
    string fieldCopy = "";
    while (fieldCopy.Length == 0 && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        fieldCopy = clipboard.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
        System.Threading.Thread.Sleep(10);
    }
    Check(fieldCopy == "sondeo", $"Ctrl+C in the search field copies the field's selection ({fieldCopy})");
    window.View.Search.Close();
    Dispatcher.UIThread.RunJobs();

    var alice = ((System.Collections.IEnumerable)list.ItemsSource!).Cast<BufferRow>().OfType<LineRow>()
        .Last(r => r.Line is { Kind: LineKind.Message, Nick: "alice" }).Line;
    window.View.SelectAt(alice, 1, 2);
    Check(window.View.SelectedText == alice.Text.Split(' ')[0], $"double click selects a word ({window.View.SelectedText})");

    var menu = list.ContextMenu!;
    menu.Open(list);
    Dispatcher.UIThread.RunJobs();
    var items = menu.Items.OfType<Avalonia.Controls.MenuItem>().ToList();
    Check(items is [{ Header: "copiar", IsEnabled: true }, { Header: "copiar enlace", IsVisible: false }], "context menu 'copiar'");
    menu.Close();
    Dispatcher.UIThread.RunJobs();
    Console.WriteLine("OK: select and copy.");
}

// Phase 1: mode lines, header modes, "(fuera del canal)", away in the status bar and tree, whois in the palette.
static void Phase1Checks(MainWindow window, Demo demo)
{
    var sessions = demo.Sessions;
    var homelab = sessions.Sessions[0];
    var lobby = sessions.Active!;
    Check(window.View.ModesText.Text == "+nt", $"header modes ({window.View.ModesText.Text})");
    var lines = ((System.Collections.IEnumerable)window.View.LinesList.ItemsSource!).Cast<BufferRow>().OfType<LineRow>().ToList();
    var voice = lines.FirstOrDefault(r => r.Line.Text == "alice da voz a bob");
    Check(voice is not null && BufferRows.NickColumn(voice.Line) == "--", "voice line 'alice da voz a bob'");
    Check(window.Status.AwayText.Text == "ausente", $"status away ({window.Status.AwayText.Text})");
    Check(window.Tree.HomeText.Text!.EndsWith("· ausente", StringComparison.Ordinal), $"tree away ({window.Tree.HomeText.Text})");
    var bob = window.Nicks.NicksList.ItemsSource!.Cast<NickRow>().FirstOrDefault(r => r.Nick == "bob");
    Check(bob is { IsAway: true }, "bob away in the nick list");

    window.Palette.Open();
    window.Palette.SetQuery("whois");
    Dispatcher.UIThread.RunJobs();
    Check(window.Palette.Items.Count > 0 && window.Palette.Items[0].Label == "/whois nick", $"palette whois ({window.Palette.Items.FirstOrDefault()?.Label})");
    window.Palette.Close();

    sessions.Active = homelab.Buffers.First(b => b.Name == "#dev");
    Dispatcher.UIThread.RunJobs();
    Check(window.View.ModesText.Text == "(fuera del canal)", $"kicked header ({window.View.ModesText.Text})");
    Check(window.Nicks.CountText.Text == "nicks [0]", $"kicked nick count ({window.Nicks.CountText.Text})");
    sessions.Active = lobby;
    Dispatcher.UIThread.RunJobs();
    Console.WriteLine("OK: phase 1 checks (modes, kick, away, palette).");
}

// Types one key (press, optional text input, release) into the window.
static void Press(MainWindow window, Key key, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
{
    var physical = key switch
    {
        >= Key.D0 and <= Key.D9 => PhysicalKey.Digit0 + (key - Key.D0),
        >= Key.A and <= Key.Z => PhysicalKey.A + (key - Key.A),
        Key.Up => PhysicalKey.ArrowUp,
        Key.Down => PhysicalKey.ArrowDown,
        Key.Escape => PhysicalKey.Escape,
        _ => PhysicalKey.Enter,
    };
    window.KeyPress(key, mods, physical, null);
    if (text is not null) window.KeyTextInput(text);
    window.KeyRelease(key, mods, physical, null);
    Dispatcher.UIThread.RunJobs();
}

// Ctrl+K palette, Alt (Linux/Windows) and ⌘ (macOS) shortcuts typed in the prompt, accent themes and the Ctrl+F search, driven by key presses.
static void Shortcuts(MainWindow window, Demo demo, string? shot)
{
    var sessions = demo.Sessions;
    var homelab = sessions.Sessions[0];
    var lobby = sessions.Active!;
    var prompt = window.Prompt.Input;
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    void Save(string name)
    {
        if (shot is null) return;
        Pump();
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shot))!, name);
        (window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered")).Save(path);
        Console.WriteLine($"OK: frame saved to {path}");
    }
    object? Focused() => window.FocusManager?.GetFocusedElement();

    prompt.Focus();
    Dispatcher.UIThread.RunJobs();
    Check(ReferenceEquals(Focused(), prompt), "prompt focused");

    // Ctrl+K from the prompt: palette open, unread buffers first, focus in its query field.
    Press(window, Key.K, RawInputModifiers.Control);
    var palette = window.Palette;
    Check(palette.IsOpen, "Ctrl+K opens the palette");
    Check(palette.Items.Count > 10 && palette.Items[0].Label == "#dev · homelab", $"palette entries ({palette.Items[0].Label})");
    Check(ReferenceEquals(Focused(), palette.Query), "palette query focused");
    Check(palette.Rows.Children.Count == palette.Items.Count, "palette rows");
    int entries = palette.Items.Count;
    Save("palette.png");
    Press(window, Key.Down);
    Check(palette.SelectedIndex == 1, "↓ moves the palette selection");
    Press(window, Key.Up);
    Press(window, Key.Up);
    Check(palette.SelectedIndex == palette.Items.Count - 1, "↑ wraps around");
    Press(window, Key.Escape);
    Check(!palette.IsOpen && ReferenceEquals(Focused(), prompt), "Esc closes the palette, focus back in the prompt");

    // Ctrl+K toggles; "ambar" + Enter picks the amber accent, applied live and saved.
    Press(window, Key.K, RawInputModifiers.Control);
    Press(window, Key.K, RawInputModifiers.Control);
    Check(!palette.IsOpen, "Ctrl+K closes the palette");
    Press(window, Key.K, RawInputModifiers.Control);
    palette.SetQuery("ambar");
    Dispatcher.UIThread.RunJobs();
    Check(palette.Items[0].Label == "tema: acento ámbar", "accent-insensitive palette search");
    Press(window, Key.Enter);
    var accent = (ISolidColorBrush)Application.Current!.Resources["AccentBrush"]!;
    Check(!palette.IsOpen && accent.Color == Color.Parse("#FFB547") && demo.Config.Accent == "#FFB547", "amber accent applied and stored");
    Check(ReferenceEquals(Focused(), prompt), "focus back in the prompt after running an entry");
    window.ApplyAccent("#7EE08A");

    // A palette command fills the prompt.
    Press(window, Key.K, RawInputModifiers.Control);
    palette.SetQuery("/join");
    Dispatcher.UIThread.RunJobs();
    Press(window, Key.Enter);
    Check(window.Prompt.InputText == "/join ", "palette command typed into the prompt");
    window.Prompt.SetInput("");

    // Linux/Windows: Alt shortcuts while typing; the text the key press would type is dropped.
    window.MacShortcuts = false;
    Press(window, Key.D2, RawInputModifiers.Alt, "™");
    Check(ReferenceEquals(sessions.Active, sessions.BufferByIndex(homelab, 2)), "Alt+2 goes to buffer 2");
    Check(window.Prompt.InputText == "", $"Alt+2 typed nothing ('{window.Prompt.InputText}')");
    window.KeyTextInput("hola");
    Dispatcher.UIThread.RunJobs();
    Check(window.Prompt.InputText == "hola", "typing still works after a shortcut");
    window.Prompt.SetInput("");
    Press(window, Key.Up, RawInputModifiers.Alt);
    Check(ReferenceEquals(sessions.Active, lobby), "Alt+↑ previous buffer");
    Press(window, Key.Down, RawInputModifiers.Alt);
    Check(ReferenceEquals(sessions.Active, sessions.BufferByIndex(homelab, 2)), "Alt+↓ next buffer");
    Press(window, Key.D1, RawInputModifiers.Alt);
    Check(ReferenceEquals(sessions.Active, lobby), "Alt+1 back to #lobby");
    bool nicks = window.Nicks.IsVisible;
    Press(window, Key.M, RawInputModifiers.Alt);
    Check(window.Nicks.IsVisible != nicks, "Alt+M toggles the nick list");
    Press(window, Key.M, RawInputModifiers.Alt);
    Check(window.Nicks.IsVisible == nicks, "Alt+M toggles it back");

    // macOS: Option always types (⌥3 is "#" on a Spanish Mac); the shortcuts use ⌘.
    window.MacShortcuts = true;
    Press(window, Key.D3, RawInputModifiers.Alt, "#");
    Check(ReferenceEquals(sessions.Active, lobby) && window.Prompt.InputText == "#", $"mac: ⌥3 types '#' ('{window.Prompt.InputText}')");
    window.Prompt.SetInput("");
    Press(window, Key.D2, RawInputModifiers.Meta);
    Check(ReferenceEquals(sessions.Active, sessions.BufferByIndex(homelab, 2)), "mac: ⌘2 goes to buffer 2");
    Press(window, Key.Up, RawInputModifiers.Meta);
    Check(ReferenceEquals(sessions.Active, lobby), "mac: ⌘↑ previous buffer");
    Press(window, Key.Down, RawInputModifiers.Meta);
    Press(window, Key.D1, RawInputModifiers.Meta);
    Check(ReferenceEquals(sessions.Active, lobby), "mac: ⌘↓ then ⌘1");
    Press(window, Key.M, RawInputModifiers.Meta);
    Check(window.Nicks.IsVisible == nicks, "mac: ⌘M is left to the system");
    Press(window, Key.M, RawInputModifiers.Meta | RawInputModifiers.Shift);
    Check(window.Nicks.IsVisible != nicks, "mac: ⌘⇧M toggles the nick list");
    Press(window, Key.M, RawInputModifiers.Meta | RawInputModifiers.Shift);
    Press(window, Key.K, RawInputModifiers.Meta);
    Check(palette.IsOpen, "mac: ⌘K opens the palette");

    // Esc closes the palette even when the focus left its field.
    prompt.Focus();
    Dispatcher.UIThread.RunJobs();
    Press(window, Key.Escape);
    Check(!palette.IsOpen, "Esc closes the palette with the focus elsewhere");

    // The header Ctrl+K button toggles: a click while open closes it.
    var button = window.Tree.PaletteButton;
    var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
    void Click()
    {
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
    Click();
    Check(palette.IsOpen, "Ctrl+K button opens the palette");
    Click();
    Check(!palette.IsOpen, "Ctrl+K button closes the palette");
    window.MacShortcuts = OperatingSystem.IsMacOS();

    // Ctrl+F: highlight, n/m, Enter/Shift+Enter, Esc.
    Press(window, Key.F, RawInputModifiers.Control);
    var search = window.View.Search;
    Check(search.IsVisible && ReferenceEquals(Focused(), search.Field), "Ctrl+F opens the search bar");
    search.SetTerm("historial");
    Dispatcher.UIThread.RunJobs();
    int matches = window.View.SearchMatches.Count;
    Check(matches >= 2 && window.View.SearchMatch == matches - 1, $"search matches ({matches})");
    Check(search.CountLabel == $"{matches}/{matches}", $"search count ({search.CountLabel})");
    Press(window, Key.Enter);
    Check(search.CountLabel == $"{matches - 1}/{matches}", $"Enter: previous match ({search.CountLabel})");
    Press(window, Key.Enter, RawInputModifiers.Shift);
    Press(window, Key.Down);
    Check(search.CountLabel == $"1/{matches}", $"↓ wraps to the first match ({search.CountLabel})");
    Press(window, Key.Up);
    Pump();
    int highlighted = window.View.LinesList.GetVisualDescendants().OfType<BufferLineView>().Sum(v => v.HighlightedRuns);
    Check(highlighted >= matches, $"matches highlighted ({highlighted})");
    Save("search.png");
    Press(window, Key.Escape);
    Pump();
    Check(!search.IsVisible && ReferenceEquals(Focused(), prompt), "Esc closes the search bar, focus back in the prompt");
    Check(window.View.LinesList.GetVisualDescendants().OfType<BufferLineView>().All(v => v.HighlightedRuns == 0), "highlight cleared");
    Console.WriteLine($"OK: palette ({entries} entries), shortcuts, accent and search ({matches} matches) driven by keys.");
}

// The network dialog in its three tabs (captured as dialog-{direct,local,remote}.png), its validation, and a save.
static void NetworkDialogs(MainWindow owner, string? shot)
{
    static void Pump(Func<bool>? until = null)
    {
        for (int i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (i >= 3 && (until is null || until())) return;
            Thread.Sleep(5);
        }
    }
    static void Click(Avalonia.Controls.Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    void Save(NetworkDialog d, string name)
    {
        if (shot is null) return;
        Pump();
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shot))!, name);
        (d.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered")).Save(path);
        Console.WriteLine($"OK: frame saved to {path}");
    }

    var config = Demo.DialogConfig();

    var direct = new NetworkDialog(config, config.Networks[0]);
    direct.Show();
    Pump();
    Check(direct.ServerPanel.IsVisible, "server fields");
    Check(direct.HeaderText.Text == "editar red Libera.Chat" && direct.NickBox.Text == "nova", "dialog header and identity");
    Check(direct.Icon is not null, "dialog icon");
    Check(direct.ServerPasswordRow.IsVisible && direct.NetworkIdentityPanel.IsVisible, "direct: server password and own identity");
    Check(direct.NetworkNickBox.Text == "" && direct.NetworkNickBox.Watermark == "nova"
          && direct.NetworkRealNameBox.Watermark == "Nova R", "own identity empty, shared one as placeholder");
    direct.NickBox.Text = "nova_";
    Pump();
    Check(direct.NetworkNickBox.Watermark == "nova_", "placeholder follows the shared nick");
    direct.NickBox.Text = "nova";
    Pump();
    Check(direct.AltNickBox.IsEffectivelyVisible && direct.AltNickBox.Watermark == "nova_", $"direct: alt nick, nick_ as placeholder ({direct.AltNickBox.Watermark})");
    direct.NetworkNickBox.Text = "nova_lib";
    Pump();
    Check(direct.AltNickBox.Watermark == "nova_lib_", "alt nick placeholder follows this network's nick");
    direct.NetworkNickBox.Text = "";
    Check(direct.AutojoinBox.Watermark == NetworkDialogModel.AutojoinHint, "autojoin hint");
    Check(direct.ConnectCommandsBox.IsEffectivelyVisible && direct.ConnectCommandsBox.AcceptsReturn, "direct: commands on connect");
    direct.AltNickBox.Text = "nova bis";
    Click(direct.SaveButton);
    Pump(() => direct.ErrorText.Text?.StartsWith("nick alterno", StringComparison.Ordinal) == true);
    Check(direct.ErrorText.Text == "nick alterno: sin espacios", $"bad alt nick refused ({direct.ErrorText.Text})");
    direct.AltNickBox.Text = "nova_";
    direct.ConnectCommandsBox.Text = "msg NickServ IDENTIFY x";
    Click(direct.SaveButton);
    Pump(() => direct.ErrorText.Text == NetworkDialogModel.ConnectCommandError(1));
    Check(direct.ErrorText.Text == NetworkDialogModel.ConnectCommandError(1), $"command without / refused ({direct.ErrorText.Text})");
    direct.ConnectCommandsBox.Text = "/msg NickServ IDENTIFY …\n/mode nova +x";
    direct.AutojoinBox.Text = "#avalonia #priv:clave";
    Check(direct.ProxyPanel.IsVisible && !direct.ProxyHostRow.IsEnabled, "direct: proxy panel, fields off until checked");
    direct.ProxyCheck.IsChecked = true;
    direct.ProxyHostBox.Text = "";
    Pump();
    Check(direct.ProxyHostRow.IsEnabled && direct.ProxyLoginRow.IsEnabled, "proxy fields on when checked");
    Click(direct.SaveButton);
    Pump(() => direct.ErrorText.Text == NetworkDialogModel.EmptyProxyHostError);
    Check(direct.ErrorText.Text == NetworkDialogModel.EmptyProxyHostError, $"empty proxy host refused ({direct.ErrorText.Text})");
    direct.ProxyCheck.IsChecked = false;
    Pump();
    Save(direct, "dialog-direct.png");
    Check(direct.Bounds.Height <= 760, $"dialog fits ({direct.Bounds.Height})");
    direct.FieldsScroll.ScrollToEnd();
    Save(direct, "dialog-direct-end.png");
    direct.Close();

    // A new network: a duplicate name is refused, then a valid one closes with the entry.
    var added = new NetworkDialog(config, null);
    var result = added.ShowDialog<NetworkEntry?>(owner);
    Pump();
    Check(added.HeaderText.Text == "agregar red" && added.ServerPanel.IsVisible, "new network dialog");
    added.NameBox.Text = "libera.chat";
    added.HostBox.Text = "irc.oftc.net";
    Click(added.SaveButton);
    Pump();
    Check(added.ErrorText.Text == SexyIRC.App.Presentation.NetworkDialogModel.DuplicateNameError && !result.IsCompleted, "duplicate name refused");
    added.NameBox.Text = "OFTC";
    added.NickBox.Text = "nova2";
    added.NetworkNickBox.Text = "nova_oftc";
    added.ServerPasswordBox.Text = "pw";
    added.AltNickBox.Text = "nova_oftc_";
    added.ConnectCommandsBox.Text = " /msg NickServ IDENTIFY x \n\n";
    Click(added.SaveButton);
    Pump(() => result.IsCompleted);
    Check(result.IsCompleted && result.Result is { Name: "OFTC", Host: "irc.oftc.net", Nick: "nova_oftc", ServerPassword: "pw", AltNick: "nova_oftc_" }
          && result.Result.ConnectCommands is ["/msg NickServ IDENTIFY x"], "saved entry");
    Check(config.Nick == "nova2" && config.Networks.Count == 2, "identity written, networks left to the caller");
    Check(added.PresetBox.IsEffectivelyVisible, "add dialog offers known networks");
    var presetResult = new NetworkDialog(config, null);
    presetResult.Show();
    Pump();
    presetResult.PresetBox.SelectedIndex = 0;
    Pump();
    Check(presetResult.HostBox.Text == "irc.libera.chat" && presetResult.PortBox.Text == "6697"
          && presetResult.TlsCheck.IsChecked == true && presetResult.AllowInvalidCertCheck.IsChecked == false, "preset Libera.Chat fills the server");
    presetResult.PresetBox.SelectedIndex = 2;
    Pump();
    Check(presetResult.AllowInvalidCertCheck.IsChecked == true, "preset EFnet ticks the certificate box");
    presetResult.PresetBox.SelectedIndex = 0;
    Pump();
    Check(presetResult.AllowInvalidCertCheck.IsChecked == false, "choosing Libera.Chat again clears it");
    Check(presetResult.PresetBox.SelectedIndex == -1, $"preset choice resets ({presetResult.PresetBox.SelectedIndex})");
    presetResult.HostBox.Text = "irc.otro.example";
    presetResult.PresetBox.SelectedIndex = 0;
    Pump();
    Check(presetResult.HostBox.Text == "irc.libera.chat", "the same preset applies again");
    Check(presetResult.PresetRow.IsVisible, "known networks row shown");
    presetResult.Close();
    var editing = new NetworkDialog(config, config.Networks[0]);
    editing.Show();
    Pump();
    Check(!editing.PresetBox.IsEffectivelyVisible, "edit dialog has no known networks");
    editing.Close();
    Console.WriteLine("OK: network dialog built; validation and save.");
}

// First start with no networks and a (fake) Halloy config: its servers appear in the tree, the first one is active and
// shows the summary; the palette offers the manual import. Never the user's real Halloy file.
static void HalloyFirstStart(string? shot)
{
    string dir = Path.Combine(Path.GetTempPath(), $"sexyirc-headless-halloy-{Guid.NewGuid():N}");
    Directory.CreateDirectory(dir);
    try
    {
        string halloy = Path.Combine(dir, "config.toml");
        File.WriteAllText(halloy, """
            [servers.fakenet]
            nickname = "fakenick"
            server = "irc.fakenet.example"
            channels = ["#fake"]

            [servers.fakeznc]
            server = "znc.fake.example"
            port = 7000
            use_tls = false
            username = "admin/fake"
            password = "fake-pw"
            """);
        var config = new NetworkConfig { Nick = "nova" };
        var sessions = new SessionManager(config, o => new IrcClient(o, _ => { }), a => a(), save: _ => { });
        var window = new MainWindow(sessions, config, save: _ => { }, halloyConfigPath: halloy);
        Check(sessions.Active is null, "no networks, nothing active before opening");
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Check(config.HalloyImported && sessions.Sessions.Count == 2, "Halloy servers imported once at first start");
        Check(ReferenceEquals(sessions.Active, sessions.Sessions[0].ServerBuffer), "first imported network active");
        var rows = ((System.Collections.IEnumerable)window.View.LinesList.ItemsSource!).Cast<BufferRow>().ToList();
        Check(rows.OfType<LineRow>().Any(r => r.Line.Text == "Importadas 2 redes de Halloy: fakenet, fakeznc"), "import summary shown");
        Check(window.Tree.Rows.Children.Count >= 2, "imported networks in the tree");
        window.Palette.Open();
        Dispatcher.UIThread.RunJobs();
        Check(window.Palette.Source!("halloy").FirstOrDefault()?.Label == "importar redes de Halloy", "palette offers the Halloy import");
        window.Palette.Close();
        if (shot is not null)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shot))!, "halloy-first-start.png");
            window.CaptureRenderedFrame()?.Save(path);
            Console.WriteLine($"OK: frame saved to {path}");
        }
        window.Close();
        Console.WriteLine("OK: Halloy servers imported at first start, summary shown, palette command offered.");
    }
    finally
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}

// A channel with a local log (temp folder, never the user's): opening it shows the log tail dimmed, after the
// "historial local" separator.
static void LocalLogCheck()
{
    string dir = Directory.CreateTempSubdirectory("sexyirc-headless-log-").FullName;
    try
    {
        var log = new ChatLog(dir);
        var yesterday = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(20));
        log.Append("homelab", "#lobby", new BufferLine(yesterday, LineKind.Message, "alice", "uno", false, false, false));
        log.Append("homelab", "#lobby", new BufferLine(yesterday.AddMinutes(1), LineKind.Message, "bob", "dos", false, false, false));
        log.Append("homelab", "#lobby", new BufferLine(yesterday.AddMinutes(2), LineKind.Message, "alice", "tres", false, false, false));
        var demo = Demo.Build(log: log);
        var window = new MainWindow(demo.Sessions, demo.Config, save: _ => { });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var rows = ((System.Collections.IEnumerable)window.View.LinesList.ItemsSource!).Cast<BufferRow>().ToList();
        Check(rows.Count >= 4 && rows[0] is LocalLogRow, "local log separator is the first row");
        Check(rows.Skip(1).Take(3).All(r => r is LineRow { Line.FromLog: true }), "three dimmed lines from the local log");
        window.Close();
        Console.WriteLine("OK: local log loaded (3 lines).");
    }
    finally
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}

// Comfort while chatting: ↑/↓ history, Tab completion of /commands, #channels and recent speakers, PageUp/PageDown and
// Ctrl+End, a long paste that asks first, hidden joins/parts (one rebuild for a netsplit) and the header at the minimum size.
static void ComfortChecks(MainWindow window, Demo demo)
{
    var sessions = demo.Sessions;
    var homelab = sessions.Sessions[0];
    string me = homelab.Nick;
    var prompt = window.Prompt.Input;
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    void Key1(Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        window.KeyRelease(key, mods, PhysicalKey.None, null);
        Pump();
    }
    void Send(string text)
    {
        prompt.Text = text;
        prompt.CaretIndex = text.Length;
        Key1(Key.Enter);
    }

    demo.Homelab($":{me}!u@h JOIN #comodo");
    demo.Homelab($":srv 353 {me} = #comodo :{me} @zed +bea bob");
    demo.Homelab($":srv 366 {me} #comodo :End of /NAMES list.");
    var comodo = homelab.Buffers.First(b => b.Name == "#comodo");
    sessions.Active = comodo;
    window.Prompt.FocusInput();
    Pump();

    // ↑/↓: the sent lines of this buffer, back to the unsent draft.
    Send("hola uno");
    Send("hola dos");
    prompt.Text = "borrador";
    Key1(Key.Up);
    Check(window.Prompt.InputText == "hola dos", $"↑ recalls the last line ({window.Prompt.InputText})");
    Key1(Key.Up);
    Check(window.Prompt.InputText == "hola uno", $"↑↑ recalls the one before ({window.Prompt.InputText})");
    Key1(Key.Down);
    Key1(Key.Down);
    Check(window.Prompt.InputText == "borrador", $"↓ past the newest gives the draft back ({window.Prompt.InputText})");
    Check(window.Prompt.HistoryOf(comodo).SequenceEqual(["hola uno", "hola dos"]), "history kept per buffer");

    // Tab: /commands, #channels, and the latest speaker before the higher-ranked nick.
    window.Prompt.SetInput("/hel");
    Key1(Key.Tab);
    Check(window.Prompt.InputText == "/help ", $"Tab completes a command ({window.Prompt.InputText})");
    window.Prompt.SetInput("ven a #com");
    Key1(Key.Tab);
    Check(window.Prompt.InputText == "ven a #comodo ", $"Tab completes a channel ({window.Prompt.InputText})");
    demo.Homelab(":bob!u@h PRIVMSG #comodo :alguien?");
    window.Prompt.SetInput("b");
    Key1(Key.Tab);
    Check(window.Prompt.InputText == "bob: ", $"Tab offers the latest speaker first ({window.Prompt.InputText})");
    Key1(Key.Tab);
    Check(window.Prompt.InputText == "bea: ", $"then the others by rank ({window.Prompt.InputText})");
    window.Prompt.SetInput("");

    // PageUp/PageDown scroll a page; Ctrl+End (⌘End on macOS) goes back to the newest line.
    for (int i = 0; i < 120; i++) demo.Homelab($":zed!u@h PRIVMSG #comodo :línea {i}");
    Pump();
    Check(window.View.FollowsEnd, "the view follows the end");
    Key1(Key.PageUp);
    Check(!window.View.FollowsEnd, "PageUp scrolls up");
    Key1(Key.PageDown);
    Key1(Key.PageUp);
    Key1(Key.End, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
    Check(window.View.FollowsEnd, "Ctrl+End jumps to the newest line");

    // A paste of 7 lines asks first: refused sends nothing; accepted goes out paced.
    var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)!.Clipboard!;
    var asked = new List<string>();
    bool answer = false;
    window.Prompt.Confirm = (message, confirm) => { asked.Add($"{message} [{confirm}]"); return Task.FromResult(answer); };
    clipboard.SetTextAsync(string.Join("\n", Enumerable.Range(1, 7).Select(i => $"pegado {i}"))).GetAwaiter().GetResult();
    int sentBefore = demo.HomelabSent.Count;
    window.Prompt.Input.Paste();
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (asked.Count == 0 && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(10); }
    Pump();
    Check(asked.SequenceEqual(["¿enviar 7 líneas en #comodo? [enviar]"]), $"long paste asks ({string.Join("|", asked)})");
    Check(demo.HomelabSent.Count == sentBefore, "refused paste sends nothing");
    answer = true;
    window.Prompt.Input.Paste();
    deadline = DateTime.UtcNow.AddSeconds(5);
    while (asked.Count < 2 && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(10); }
    Pump();
    // The paste queue keeps its pace (the earlier paste's timer may still be running): one line per interval.
    demo.AdvanceTimers(PasteQueue.Interval * 9);
    var pasted = demo.HomelabSent.Where(l => l.StartsWith("PRIVMSG #comodo :pegado", StringComparison.Ordinal)).ToList();
    Check(pasted.SequenceEqual(Enumerable.Range(1, 7).Select(i => $"PRIVMSG #comodo :pegado {i}")), $"accepted paste: all lines sent in order ({pasted.Count})");

    // "ocultar entradas y salidas": a netsplit of quiet people is one rebuild and shows none of its lines.
    window.View.HideJoinParts = true;
    Pump();
    int rebuilds = window.View.RefreshCount;
    for (int i = 0; i < 300; i++) demo.Homelab($":quiet{i}!u@split.example JOIN #comodo");
    for (int i = 0; i < 300; i++) demo.Homelab($":quiet{i}!u@split.example QUIT :*.net *.split");
    demo.Homelab(":zed!u@h QUIT :adiós");
    Pump();
    Check(window.View.RefreshCount - rebuilds == 1, $"rows rebuilt once for a filtered netsplit ({window.View.RefreshCount - rebuilds})");
    var shown = ((System.Collections.IEnumerable)window.View.LinesList.ItemsSource!).Cast<BufferRow>().OfType<LineRow>().ToList();
    Check(!shown.Any(r => r.Line.Nick.StartsWith("quiet", StringComparison.Ordinal)), "quiet people's joins and quits hidden");
    Check(shown[^1].Line is { Kind: LineKind.Quit, Nick: "zed" }, "a recent speaker's quit still shows");
    Check(comodo.Lines.Count(l => l.Nick.StartsWith("quiet", StringComparison.Ordinal)) == 600, "the buffer keeps every line");
    window.View.HideJoinParts = false;
    Pump();

    // The minimum window: the header buttons keep their full size, inside the header, without overlapping.
    double w = window.Width, h = window.Height;
    window.Width = window.MinWidth;
    window.Height = window.MinHeight;
    comodo.Topic = "un tema muy largo que no cabe de ninguna manera en la cabecera de una ventana pequeña";
    demo.Homelab($":{me}!u@h PART #comodo");
    Pump();
    var view = window.View;
    Avalonia.Rect In(Avalonia.Controls.Control c) => new(c.TranslatePoint(default, view.Header) ?? default, c.Bounds.Size);
    var search = In(view.SearchButton);
    var nicks = In(view.NicksButton);
    var modes = In(view.ModesText);
    var topic = In(view.TopicText);
    var title = In(view.TitleText);
    double right = view.Header.Bounds.Width - view.Header.Padding.Right;
    Check(nicks.Right <= right + 0.5 && search.Right <= nicks.Left && modes.Right <= search.Left + 0.5,
        $"header buttons inside and apart (modes {modes}, search {search}, nicks {nicks}, width {view.Header.Bounds.Width})");
    // DesiredSize includes the margin.
    bool Whole(Avalonia.Controls.Control c, Avalonia.Rect r) => c.DesiredSize.Width - c.Margin.Left - c.Margin.Right <= r.Width + 0.5;
    Check(Whole(view.SearchButton, search) && Whole(view.NicksButton, nicks), $"header buttons not cut ({view.SearchButton.DesiredSize} in {search}, {view.NicksButton.DesiredSize} in {nicks}, hints {view.SearchKeyHint.IsVisible})");
    Check(title.Right <= topic.Left && (topic.Width == 0 || topic.Right <= modes.Left + 0.5), $"title and topic before the modes (title {title}, topic {topic})");
    Check(view.ModesText.Text == "(fuera del canal)", "out-of-channel mark in the header");
    window.Width = w;
    window.Height = h;
    Pump();
    Console.WriteLine("OK: comfort checks (history, completion, paging, paste confirm, hidden joins, header).");
}

// First start: the server buffers say how to connect; connecting without a nick asks for one ("elige tu nick"), which
// is validated with IrcNick; cancelling it does not connect. Fake clients only: nothing reaches the network.
static void NickPromptCheck(string? shot)
{
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    var config = NetworkConfig.Defaults();
    var clients = new List<IrcClient>();
    var sessions = new SessionManager(config, o => { var c = new IrcClient(o, _ => { }, TimeProvider.System); clients.Add(c); return c; },
        a => a(), save: _ => { });
    var window = new MainWindow(sessions, config, save: _ => { });
    window.Show();
    Pump();
    var libera = sessions.Sessions[0];
    Check(libera.ServerBuffer.Lines.Count == 1 && libera.ServerBuffer.Lines[0].Text == UiText.ConnectHint, "connect hint in the first server buffer");
    Check(config.NickUnset, "no nick at first start");

    NickPromptDialog? prompt = null;
    window.NickPromptOpened += (_, d) => prompt = d;
    sessions.Active = libera.ServerBuffer;
    window.Prompt.SetInput("/join linux");
    Press(window, Key.Enter);
    Pump();
    Check(prompt is not null && prompt.IsVisible, "/join on a network that is down asks for the nick");
    Check(prompt!.HeaderText.Text == "elige tu nick" && prompt.HintText.Text!.Contains("⋯ → editar", StringComparison.Ordinal),
        "nick prompt texts");
    prompt.NickBox.Text = "pe pe";
    Check(!prompt.TryAccept() && prompt.ErrorText.IsVisible && prompt.ErrorText.Text == "sin espacios" && !prompt.HintText.IsVisible,
        "invalid nick: the reason replaces the hint");
    prompt.NickBox.Text = "pepe";
    Pump();
    Check(!prompt.ErrorText.IsVisible && prompt.HintText.IsVisible, "typing clears the reason");
    if (shot is not null)
    {
        Pump();
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shot))!, "nick-prompt.png");
        (prompt.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered")).Save(path);
        Console.WriteLine($"OK: frame saved to {path}");
    }
    prompt.CancelButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Pump();
    Check(clients.Count == 0 && libera.State == SessionState.Disconnected && config.NickUnset, "cancel: no connection, no nick");

    // /reconnect goes through the same prompt (as every way of connecting); accepting saves the nick and connects.
    prompt = null;
    window.Prompt.SetInput("/reconnect");
    Press(window, Key.Enter);
    Pump();
    Check(prompt is not null, "/reconnect asks for the nick too");
    prompt!.NickBox.Text = "pepe";
    Check(prompt.TryAccept(), "valid nick accepted");
    Pump();
    Check(config.Nick == "pepe" && clients.Count == 1, "the nick is saved and the network connects");
    window.Close();
    Pump();
    Console.WriteLine("OK: connect hint; nick prompt validates, cancels and saves.");
}

// App Store guideline 1.2: the moderation notice of the first start ([acepto] saves it, [salir] closes the app, never
// again once accepted), and reporting abuse from the nick menu opens a mailto (recorded, nothing opens).
static void TermsAndReportCheck(string? shot)
{
    void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    var demo = Demo.Build();
    var launched = new List<Uri>();
    int saves = 0;
    var window = new MainWindow(demo.Sessions, demo.Config, save: _ => saves++, launcher: new RecordingLauncher(launched), askTerms: true);
    TermsDialog? terms = null;
    window.TermsDialogOpened += (_, d) => terms = d;
    window.Show();
    Pump();
    Check(terms is { IsVisible: true }, "first start shows the moderation notice");
    Check(terms!.HeaderText.Text == "antes de empezar" && terms.MessageText.Text == UiText.TermsText, "moderation notice texts");
    Check(terms.MessageText.Text!.Contains("/report nick", StringComparison.Ordinal) && terms.MessageText.Text.Contains("24 h", StringComparison.Ordinal),
        "the notice says how to report");
    if (shot is not null)
    {
        Pump();
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shot))!, "terms.png");
        (terms.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered")).Save(path);
        Console.WriteLine($"OK: frame saved to {path}");
    }
    terms.AcceptButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Pump();
    Check(demo.Config.AcceptedTerms && saves > 0 && !terms.IsVisible, "[acepto] closes the notice and saves it");

    // Nick menu → "reportar abuso…": a mailto with the nick, and how to block it (not ignored by itself).
    var homelab = demo.Sessions.Sessions[0];
    var lobby = homelab.Buffers.First(b => b.Name == "#lobby");
    demo.Sessions.Active = lobby;
    Pump();
    var list = window.Nicks.NicksList;
    var rows = ((IEnumerable<NickRow>)list.ItemsSource!).ToList();
    int index = rows.FindIndex(r => !r.IsSelf);
    var nick = rows[index].Nick;
    list.ScrollIntoView(index);
    Dispatcher.UIThread.RunJobs();
    var item = list.ContainerFromIndex(index)!;
    item.RaiseEvent(new Avalonia.Controls.ContextRequestedEventArgs { RoutedEvent = Avalonia.Controls.Control.ContextRequestedEvent, Source = item });
    Dispatcher.UIThread.RunJobs();
    var menu = window.Nicks.LastMenu!;
    menu.Items.OfType<Avalonia.Controls.MenuItem>().First(i => i.Header as string == UiText.ReportAbuse)
        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
    Pump();
    menu.Close();
    Check(launched.Count == 1 && launched[0].Scheme == "mailto" && launched[0].AbsoluteUri.StartsWith($"mailto:{AppInfo.SupportEmail}?", StringComparison.Ordinal),
        "reportar abuso opens a mailto to support");
    Check(Uri.UnescapeDataString(launched[0].AbsoluteUri).Contains($"nick reportado: {nick}", StringComparison.Ordinal), "the report names the nick");
    Check(lobby.Lines[^1].Text == $"reporte preparado en tu correo · para bloquear: /ignore {nick}", $"report line ({lobby.Lines[^1].Text})");
    Check(homelab.Ignores.Count == 0, "reporting does not ignore");
    window.Close();
    Pump();

    // [salir]: the window closes, nothing connects, nothing is saved.
    var config = NetworkConfig.Defaults();
    config.Networks[0].AutoConnect = true;
    var clients = new List<IrcClient>();
    var sessions = new SessionManager(config, o => { var c = new IrcClient(o, _ => { }, TimeProvider.System); clients.Add(c); return c; },
        a => a(), save: _ => { });
    saves = 0;
    var second = new MainWindow(sessions, config, save: _ => saves++, autoConnect: true, askTerms: true);
    bool closed = false;
    second.Closed += (_, _) => closed = true;
    terms = null;
    second.TermsDialogOpened += (_, d) => terms = d;
    second.Show();
    Pump();
    Check(terms is { IsVisible: true } && clients.Count == 0, "nothing connects before the notice is accepted");
    terms!.QuitButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    for (int i = 0; i < 20 && !closed; i++) { Pump(); Thread.Sleep(10); }
    Check(closed && clients.Count == 0 && saves == 0 && !config.AcceptedTerms, "[salir] closes the app without connecting");

    // Accepted once: never asked again.
    var accepted = Demo.Build();
    accepted.Config.AcceptedTerms = true;
    var third = new MainWindow(accepted.Sessions, accepted.Config, save: _ => { }, askTerms: true);
    terms = null;
    third.TermsDialogOpened += (_, d) => terms = d;
    third.Show();
    Pump();
    Check(terms is null, "an accepted notice is not shown again");
    third.Close();
    Pump();
    Console.WriteLine("OK: moderation notice (accept, quit, once); report abuse from the nick menu.");
}

static void Check(bool condition, string what)
{
    if (!condition) throw new InvalidOperationException($"check failed: {what}");
}

/// <summary>Records the URLs the window would open, and opens nothing.</summary>
internal sealed class RecordingLauncher(List<Uri> opened) : ILinkLauncher
{
    public bool Open(Uri uri)
    {
        opened.Add(uri);
        return true;
    }
}

/// <summary>The mockup's content: homelab and Libera.Chat connected, OFTC disconnected.</summary>
internal sealed class Demo
{
    public required SessionManager Sessions { get; init; }
    public required NetworkConfig Config { get; init; }

    /// <summary>Feeds a raw line to homelab's client.</summary>
    public required Action<string> Homelab { get; init; }

    /// <summary>Lines homelab's client has written to the wire.</summary>
    public required IReadOnlyList<string> HomelabSent { get; init; }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;

        // Timers never fire on their own (a real one would run PasteQueue/lag callbacks on a pool thread while the
        // checks run); Advance fires the due ones on the calling thread.
        private readonly List<ManualTimer> _timers = [];
        private TimeSpan _elapsed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new ManualTimer(this, callback, state);
            t.Change(dueTime, period);
            _timers.Add(t);
            return t;
        }

        public void Advance(TimeSpan by)
        {
            var target = _elapsed + by;
            while (_timers.Where(t => t.Due is { } d && d <= target).MinBy(t => t.Due) is { } next)
            {
                _elapsed = next.Due!.Value;
                next.Fire();
            }
            _elapsed = target;
        }

        private sealed class ManualTimer(Clock owner, TimerCallback callback, object? state) : ITimer
        {
            private TimeSpan _period = Timeout.InfiniteTimeSpan;
            public TimeSpan? Due { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _period = period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._elapsed + dueTime;
                return true;
            }
            public void Fire()
            {
                Due = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : Due + _period;
                callback(state);
            }
            public void Dispose() { Due = null; owner._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private Clock _clock = null!;

    /// <summary>Moves the virtual timers (paste queue, lag pings) forward, firing the due ones here.</summary>
    public void AdvanceTimers(TimeSpan by) => _clock.Advance(by);
    private DateTimeOffset At(int h, int m) => new(DateTime.Today.AddHours(h).AddMinutes(m));
    private string Tag(int h, int m) => "@time=" + At(h, m).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    /// <param name="lobbyLines">Whether #lobby gets its history and live lines now; otherwise the caller feeds them
    /// with <see cref="FeedLobby"/> (the README's reconnection animation).</param>
    /// <param name="log">Local chat log of the sessions; the README captures never pass one.</param>
    /// <param name="phase1Events">Adds our own away, bob away and a kick from #dev: only for the headless checks, the README images stay as they were.</param>
    public static Demo Build(bool lobbyLines = true, bool phase1Events = false, ChatLog? log = null)
    {
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks =
            {
                new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" },
                new NetworkEntry { Name = "Libera.Chat", Host = "irc.libera.chat" },
                new NetworkEntry { Name = "OFTC", Host = "irc.oftc.net" },
            },
        };
        var clock = new Clock();
        var clients = new Dictionary<string, (IrcClient Client, List<string> Sent)>();
        var sessions = new SessionManager(config, options =>
        {
            var sent = new List<string>();
            var client = new IrcClient(options, sent.Add, clock);
            clients[options.DisplayName ?? options.Host] = (client, sent);
            return client;
        }, a => a(), clock, _ => { }, log, dcc: new DccOptions
        {
            DownloadFolder = Path.Combine(Path.GetTempPath(), "sexyirc-headless-dcc-" + Guid.NewGuid().ToString("N")),
            GatewayAddress = () => null,
        });
        foreach (var s in sessions.Sessions)
            s.ResolveOptions = e => Task.FromResult(e.ToConnectionOptions(config));

        // homelab
        var homelab = sessions.Sessions[0];
        sessions.ConnectAsync(homelab).GetAwaiter().GetResult();
        var (c, sent) = clients["homelab"];
        var demo = new Demo { Sessions = sessions, Config = config, Homelab = c.Receive, HomelabSent = sent, _clock = clock };
        var At = demo.At;
        var Tag = demo.Tag;
        clock.Now = At(0, 40);
        c.Receive(":irc.homelab.example CAP * LS :away-notify");
        c.Receive(":irc.homelab.example 001 nova :Welcome");
        foreach (var ch in new[] { "#lobby", "#dev", "#general", "#random" })
            c.Receive($":nova!k@pi.local JOIN {ch}");
        c.Receive(":irc.homelab.example 332 nova #lobby :Canal de pruebas · bienvenidos");
        c.Receive(":irc.homelab.example 353 nova = #lobby :@alice bob nova");
        c.Receive(":irc.homelab.example 366 nova #lobby :End of /NAMES list.");
        // Modes and a voice; with phase1Events also our own away (306 goes to the server buffer: nothing is active yet), bob away, a kick from #dev.
        c.Receive(":srv 324 nova #lobby +nt");
        c.Receive(":alice!a@h MODE #lobby +v bob");
        if (phase1Events)
        {
            c.Receive(":srv 306 nova :away");
            c.Receive(":bob!b@h AWAY :fuera");
            c.Receive(":alice!a@h KICK #dev nova :fuera");
        }
        if (lobbyLines)
            foreach (var _ in demo.FeedLobby()) { }
        c.Receive($"{Tag(1, 5)} :bob!b@h PRIVMSG #dev :¿quién revisa el PR del historial?");
        c.Receive($"{Tag(1, 6)} :alice!a@h PRIVMSG #dev :yo, en un rato");
        c.Receive($"{Tag(1, 8)} :bob!b@h PRIVMSG nova :¿viste lo del replay?");
        c.Receive($"{Tag(1, 9)} :nova!k@pi.local PRIVMSG alice :mañana lo pruebo en la laptop");
        homelab.SendLagPing();
        clock.Now = clock.Now.AddMilliseconds(12);
        c.Receive($":irc.homelab.example PONG irc.homelab.example :{sent.Last(l => l.StartsWith("PING", StringComparison.Ordinal))[6..]}");

        // Libera.Chat
        var libera = sessions.Sessions[1];
        sessions.ConnectAsync(libera).GetAwaiter().GetResult();
        var lc = clients["Libera.Chat"].Client;
        lc.Receive(":tantalum.libera.chat 001 nova :Welcome");
        foreach (var ch in new[] { "#avalonia", "#dotnet", "#linux" })
            lc.Receive($":nova!k@user/nova JOIN {ch}");

        sessions.Active = sessions.BufferByIndex(homelab, 1);
        return demo;
    }

    /// <summary>Feeds #lobby: the server's "while you were away" chathistory batch, then the live lines; yields after each step.</summary>
    public IEnumerable<string> FeedLobby()
    {
        Homelab(":irc.homelab.example BATCH +h1 chathistory #lobby");
        Homelab($"{Tag(0, 41)};batch=h1 :alice!a@h PRIVMSG #lobby :¿alguien ya probó el historial nuevo?");
        Homelab($"{Tag(0, 43)};batch=h1 :bob!b@h PRIVMSG #lobby :sí, lleva toda la noche conectada sin cortes");
        Homelab($"{Tag(0, 43)};batch=h1 :bob!b@h PRIVMSG #lobby :y al abrir la laptop el historial me trajo todo lo que se dijo");
        Homelab(":irc.homelab.example BATCH -h1");
        yield return "history";
        _clock.Now = At(1, 12);
        Homelab(":dave!~dave@pi.local JOIN #lobby");
        yield return "join";
        Homelab($"{Tag(1, 19)} :nova!k@pi.local PRIVMSG #lobby :probando SexyIRC con el diseño nuevo");
        Homelab($"{Tag(1, 19)} :nova!k@pi.local PRIVMSG #lobby :se ve mucho mejor sin la barra de arriba");
        yield return "nova";
        Homelab($"{Tag(1, 20)} :dave!~dave@pi.local PRIVMSG #lobby :nova: el árbol de canales con atajos está buenísimo");
        Homelab($"{Tag(1, 20)} :alice!a@h PRIVMSG #lobby :ojo: Ctrl+K también busca nicks en todas las redes");
        yield return "live";
    }

    /// <summary>The network dialog captures: identity, Libera.Chat with SASL, and homelab.</summary>
    public static NetworkConfig DialogConfig()
    {
        return new NetworkConfig
        {
            Nick = "nova", Username = "nova", RealName = "Nova R",
            Networks =
            {
                new NetworkEntry { Name = "Libera.Chat", Host = "irc.libera.chat", UseSasl = true, SaslAccount = "nova", SaslPassword = "pw", Autojoin = "#avalonia #dotnet" },
                new NetworkEntry { Name = "homelab", Host = "irc.homelab.example", Autojoin = "#lobby #dev" },
            },
        };
    }
}
