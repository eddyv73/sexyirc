using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class PaletteSearchTests
{
    private readonly ManualTimeProvider time = new();
    private readonly List<string> calls = [];
    private IrcClient? client;

    private async Task<SessionManager> Setup()
    {
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks = [new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" }],
        };
        var m = new SessionManager(config, o => client = new IrcClient(o, _ => { }, time), a => a(), time, _ => { });
        await m.ConnectAsync(m.Sessions[0]);
        client!.Receive(":srv 001 nova :Welcome");
        client.Receive(":nova!u@h JOIN #alfa");
        client.Receive(":nova!u@h JOIN #dev");
        m.Active = m.Sessions[0].Buffers.Single(b => b.Name == "#alfa");
        client.Receive(":bob!u@h PRIVMSG #dev :uno");
        client.Receive(":bob!u@h PRIVMSG #dev :dos");
        return m;
    }

    private PaletteActions Actions() => new(
        b => calls.Add($"open:{b.Name}"),
        s => calls.Add($"toggle:{s.Entry.Name}"),
        () => calls.Add("add"),
        s => calls.Add($"edit:{s.Entry.Name}"),
        () => calls.Add("stopbnc"),
        hex => calls.Add($"accent:{hex}"),
        cmd => calls.Add($"insert:{cmd}"));

    [Fact]
    public async Task Search_Empty_UnreadFirst()
    {
        var m = await Setup();
        var r = PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true);

        Assert.Equal("#dev · homelab", r[0].Label);
        Assert.Equal("2 sin leer", r[0].Detail);
        Assert.Equal(PaletteKind.Channel, r[0].Kind);
        Assert.Equal("#alfa · homelab", r[1].Label);
        var kinds = r.Select(i => i.Kind).ToList();
        Assert.True(kinds.IndexOf(PaletteKind.Network) > kinds.LastIndexOf(PaletteKind.Channel));
        Assert.True(kinds.IndexOf(PaletteKind.Command) > kinds.LastIndexOf(PaletteKind.Network));
        Assert.True(kinds.IndexOf(PaletteKind.Theme) > kinds.LastIndexOf(PaletteKind.Command));
        Assert.Contains(r, i => i.Label == "homelab · directo" && i.Kind == PaletteKind.Network);
        Assert.Contains(r, i => i.Label == "editar red homelab");
        Assert.Contains(r, i => i.Label == "detener bouncer local");
    }

    [Fact]
    public async Task Search_Subsequence_Matches_dv_To_dev()
    {
        var m = await Setup();
        var r = PaletteSearch.Search(m, "DV", Actions(), localBouncerSupported: true);
        Assert.Contains(r, i => i.Label == "#dev · homelab");
        Assert.DoesNotContain(r, i => i.Label == "#alfa · homelab");
    }

    [Fact]
    public async Task Search_Prefix_ScoresHigher()
    {
        var m = await Setup();
        var r = PaletteSearch.Search(m, "ag", Actions(), localBouncerSupported: true);
        Assert.Equal("agregar red", r[0].Label);
    }

    [Fact]
    public async Task Search_Theme_InvokesSetAccentWithHex()
    {
        var m = await Setup();
        var r = PaletteSearch.Search(m, "tema: acento rosa", Actions(), localBouncerSupported: true);
        r[0].Run();
        Assert.Equal(["accent:#E7A0E0"], calls);

        calls.Clear();
        foreach (var (label, hex) in new[] { ("verde", "#7EE08A"), ("ámbar", "#FFB547"), ("azul", "#6CCFF6") })
        {
            PaletteSearch.Search(m, $"tema: acento {label}", Actions(), localBouncerSupported: true)[0].Run();
            Assert.Equal($"accent:{hex}", calls.Last());
        }
    }

    [Fact]
    public async Task Search_NoLocalBouncerCommandOnWindows()
    {
        var m = await Setup();
        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), localBouncerSupported: false),
            i => i.Label == "detener bouncer local");
    }

    [Fact]
    public async Task Search_ItemsRunActions()
    {
        var m = await Setup();
        var r = PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true);
        r.First(i => i.Label == "#dev · homelab").Run();
        r.First(i => i.Kind == PaletteKind.Network).Run();
        r.First(i => i.Label == "agregar red").Run();
        r.First(i => i.Label == "/join #canal [clave]").Run();
        Assert.Equal(["open:#dev", "toggle:homelab", "add", "insert:/join "], calls);
    }

    [Fact]
    public async Task Search_MatchesDetail_ConectarFindsNetworks()
    {
        var m = await Setup();
        Assert.Contains(PaletteSearch.Search(m, "desconectar", Actions(), localBouncerSupported: true),
            i => i.Kind == PaletteKind.Network && i.Label == "homelab · directo");

        await m.DisconnectAsync(m.Sessions[0]);
        var r = PaletteSearch.Search(m, "conectar", Actions(), localBouncerSupported: true);
        Assert.Contains(r, i => i.Kind == PaletteKind.Network && i.Detail == "desconectada · conectar");
    }

    [Fact]
    public async Task Search_IgnoresAccents()
    {
        var m = await Setup();
        Assert.Equal("tema: acento ámbar", PaletteSearch.Search(m, "ambar", Actions(), localBouncerSupported: true)[0].Label);
        Assert.Equal("tema: acento ámbar", PaletteSearch.Search(m, "ÁMBAR", Actions(), localBouncerSupported: true)[0].Label);
        Assert.Contains(PaletteSearch.Search(m, "accion", Actions(), localBouncerSupported: true), i => i.Label == "/me acción");
    }

    [Fact]
    public async Task Palette_ListsNewCommands()
    {
        var m = await Setup();
        Assert.Contains(PaletteSearch.Search(m, "whois", Actions(), localBouncerSupported: true), i => i.Label == "/whois nick");
        Assert.Contains(PaletteSearch.Search(m, "kickban", Actions(), localBouncerSupported: true), i => i.Label == "/kickban nick [motivo]");
    }

    [Fact]
    public async Task Search_BufferShortcuts_OnlyForActiveNetwork()
    {
        IrcClient? second = null;
        var config = new NetworkConfig
        {
            Nick = "nova",
            Networks =
            [
                new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" },
                new NetworkEntry { Name = "Libera.Chat", Host = "irc.libera.chat" },
            ],
        };
        var m = new SessionManager(config, o =>
        {
            var c = new IrcClient(o, _ => { }, time);
            if (o.DisplayName == "homelab") client = c; else second = c;
            return c;
        }, a => a(), time, _ => { });
        foreach (var s in m.Sessions)
        {
            await m.ConnectAsync(s);
        }
        client!.Receive(":srv 001 nova :Welcome");
        client.Receive(":nova!u@h JOIN #alfa");
        second!.Receive(":srv 001 nova :Welcome");
        second.Receive(":nova!u@h JOIN #avalonia");
        m.Active = m.Sessions[0].Buffers[0];

        var r = PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true);
        Assert.Equal(UiText.Mod("1"), r.Single(i => i.Label == "#alfa · homelab").Shortcut);
        Assert.Equal("", r.Single(i => i.Label == "#avalonia · Libera.Chat").Shortcut);

        m.Active = m.Sessions[1].ServerBuffer;
        r = PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true);
        Assert.Equal("", r.Single(i => i.Label == "#alfa · homelab").Shortcut);
        Assert.Equal(UiText.Mod("1"), r.Single(i => i.Label == "#avalonia · Libera.Chat").Shortcut);
    }

    [Theory]
    [InlineData(SessionState.Connected, false, false, true)]
    [InlineData(SessionState.Connecting, false, false, true)]
    [InlineData(SessionState.Disconnected, false, false, false)]
    [InlineData(SessionState.Failed, false, false, false)]
    [InlineData(SessionState.Failed, true, false, true)]       // marked to connect, failed for good
    [InlineData(SessionState.Disconnected, true, true, true)]  // waiting to reconnect
    [InlineData(SessionState.Disconnected, false, true, true)]
    public void OffersDisconnect_WhenUpOrMarkedOrRetrying(SessionState state, bool autoConnect, bool retryPending, bool disconnect) =>
        Assert.Equal(disconnect, NetworkSession.ComputeOffersDisconnect(state, autoConnect, retryPending));

    [Fact]
    public async Task NetworkItem_FailedButMarkedToConnect_SaysDisconnect()
    {
        var m = await Setup();
        var s = m.Sessions[0];
        s.ResolveOptions = _ => Task.FromException<IrcConnectionOptions>(
            new NetworkSession.ConnectRefusedException("Indica la dirección del bouncer.", transient: false));
        await s.DisconnectAsync();
        await m.ConnectAsync(s);
        Assert.Equal(SessionState.Failed, s.State);

        var item = PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true)
            .Single(i => i.Kind == PaletteKind.Network);
        Assert.EndsWith("desconectar", item.Detail);
    }
    [Fact]
    public async Task Search_ImportHalloy_OnlyWhenOffered()
    {
        var m = await Setup();

        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true),
            i => i.Label == "importar redes de Halloy");

        var actions = Actions() with { ImportHalloy = () => calls.Add("halloy") };
        var item = PaletteSearch.Search(m, "halloy", actions, localBouncerSupported: true)[0];
        Assert.Equal("importar redes de Halloy", item.Label);
        Assert.Equal(PaletteKind.Command, item.Kind);
        item.Run();
        Assert.Equal(["halloy"], calls);
    }

    [Fact]
    public async Task SoundToggle()
    {
        var m = await Setup();
        var a = Actions() with { SoundOn = true, ToggleSound = () => calls.Add("sound") };
        var item = PaletteSearch.Search(m, "sonido", a, localBouncerSupported: false)[0];
        Assert.Equal(("sonido: activado", "desactivar"), (item.Label, item.Detail));
        item.Run();
        var off = PaletteSearch.Search(m, "sonido", a with { SoundOn = false }, false)[0];
        Assert.Equal(("sonido: desactivado", "activar"), (off.Label, off.Detail));
        Assert.Equal(["sound"], calls);
        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), false), i => i.Label.StartsWith("sonido:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NotificationsAndJoinPartToggles()
    {
        var m = await Setup();
        var a = Actions() with
        {
            NotificationsOn = true, ToggleNotifications = () => calls.Add("notif"),
            HideJoinPartsOn = false, ToggleHideJoinParts = () => calls.Add("joinparts"),
        };
        var notif = PaletteSearch.Search(m, "notificaciones", a, false)[0];
        Assert.Equal(("notificaciones: sí", "desactivar"), (notif.Label, notif.Detail));
        notif.Run();
        Assert.Equal("notificaciones: no", PaletteSearch.Search(m, "notificaciones", a with { NotificationsOn = false }, false)[0].Label);

        var hide = PaletteSearch.Search(m, "ocultar entradas", a, false)[0];
        Assert.Equal(("ocultar entradas y salidas: no", "ocultarlas"), (hide.Label, hide.Detail));
        hide.Run();
        Assert.Equal("ocultar entradas y salidas: sí", PaletteSearch.Search(m, "ocultar entradas", a with { HideJoinPartsOn = true }, false)[0].Label);
        Assert.Equal(["notif", "joinparts"], calls);
        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), false), i => i.Label.StartsWith("notificaciones", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogToggleAndFolder()
    {
        var m = await Setup();
        var a = Actions() with { LogOn = true, ToggleLog = () => calls.Add("log"), OpenLogFolder = () => calls.Add("folder") };
        var log = PaletteSearch.Search(m, "log:", a, localBouncerSupported: false)[0];
        Assert.Equal(("log: activado", "desactivar"), (log.Label, log.Detail));
        log.Run();
        Assert.Equal("log: desactivado", PaletteSearch.Search(m, "log:", a with { LogOn = false }, false)[0].Label);
        PaletteSearch.Search(m, "abrir carpeta de logs", a, false)[0].Run();
        Assert.Equal(["log", "folder"], calls);
        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), false), i => i.Label.StartsWith("log:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "colores mIRC: mostrar", "quitar")]
    [InlineData(false, "colores mIRC: quitar", "mostrar")]
    public async Task MircColorsToggle(bool on, string label, string detail)
    {
        bool toggled = false;
        var item = PaletteSearch.Search(await Setup(), "colores", Actions() with { MircColorsOn = on, ToggleMircColors = () => toggled = true },
            localBouncerSupported: true)[0];
        Assert.Equal((label, detail), (item.Label, item.Detail));
        item.Run();
        Assert.True(toggled);
    }

    [Fact]
    public async Task Search_Highlights_OfferRemoval()
    {
        var m = await Setup();
        string? removed = null;
        var a = Actions() with { Highlights = ["bouncer"], RemoveHighlight = w => removed = w };
        var r = PaletteSearch.Search(m, "resaltado", a, localBouncerSupported: true);
        Assert.Equal("resaltado: bouncer", r[0].Label);
        Assert.Equal("quitar", r[0].Detail);
        r[0].Run();
        Assert.Equal("bouncer", removed);
    }

    [Fact]
    public async Task Search_NetworkList_OfferedOnlyWithItsAction()
    {
        var m = await Setup();
        Assert.DoesNotContain(PaletteSearch.Search(m, "", Actions(), localBouncerSupported: true), i => i.Label == "lista de redes");
        bool opened = false;
        var r = PaletteSearch.Search(m, "lista de", Actions() with { OpenNetworkList = () => opened = true }, localBouncerSupported: true);
        r.First(i => i.Label == "lista de redes").Run();
        Assert.True(opened);
    }
}
