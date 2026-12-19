using System.Globalization;
using SexyIRC.App.Model;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Presentation;

/// <summary>The short texts of the main window (tree, status bar, prompt), kept out of the views so they can be tested.</summary>
public static class UiText
{
    /// <summary>
    /// Label of the app-shortcut modifier with <paramref name="key"/>: "⌘1" on macOS (Option is left for typing),
    /// "Alt+1" elsewhere. See <see cref="Shortcuts"/>.
    /// </summary>
    public static string Mod(string key, bool mac) => mac ? $"⌘{key}" : $"Alt+{key}";

    public static string Mod(string key) => Mod(key, OperatingSystem.IsMacOS());

    /// <summary>Label of the nick-list shortcut: "⌘⇧M" on macOS (⌘M minimises), "Alt+M" elsewhere.</summary>
    public static string NicksKey(bool mac) => mac ? "⌘⇧M" : "Alt+M";

    public static string NicksKey() => NicksKey(OperatingSystem.IsMacOS());

    /// <summary>Label of the jump-to-activity shortcut: "⌘J" on macOS, "Alt+A" elsewhere.</summary>
    public static string JumpKey(bool mac) => mac ? "⌘J" : "Alt+A";

    public static string JumpKey() => JumpKey(OperatingSystem.IsMacOS());

    /// <summary>Shortcut label of buffer number <paramref name="oneBased"/> (empty from 10 on: 1…9 only).</summary>
    public static string BufferKey(int oneBased, bool mac) =>
        oneBased is >= 1 and <= 9 ? Mod(oneBased.ToString(CultureInfo.InvariantCulture), mac) : "";

    public static string BufferKey(int oneBased) => BufferKey(oneBased, OperatingSystem.IsMacOS());

    /// <summary>Channel modes in the buffer header ("+lnt 50"); empty when unknown, "(fuera del canal)" when we are not in it.</summary>
    public static string HeaderModes(Buffer b) =>
        b.Kind == BufferKind.Channel && !b.IsJoined ? "(fuera del canal)" : b.Modes ?? "";

    /// <summary>Tree branch of a buffer row: "└─ " for the network's last buffer, "├─ " otherwise.</summary>
    public static string Branch(bool isLast) => isLast ? "└─ " : "├─ ";

    /// <summary>Tree sigil and name of a buffer: ("# ", "lobby") for #lobby, ("@ ", "bob") for a query.</summary>
    public static (string Sigil, string Name) TreeName(Buffer b) => b.Kind switch
    {
        BufferKind.Channel => ("# ", b.Name.StartsWith('#') ? b.Name[1..] : b.Name),
        BufferKind.Query => ("@ ", b.Name),
        _ => ("", b.Name),
    };

    /// <summary>Where a network connects, for the network list: "host:port", "host:port · socks5" through a proxy.</summary>
    public static string NetworkListServer(NetworkEntry e) =>
        $"{e.Host}:{e.Port}" + (e.UseProxy ? " · socks5" : "");

    /// <summary>
    /// Right-hand note of a network row: "directo" when connected ("· N" buffers added when the row is
    /// collapsed), "conectando…", "error" or "desconectado".
    /// </summary>
    public static string NetworkNote(SessionState state, bool collapsed, int buffers)
    {
        switch (state)
        {
            case SessionState.Connected:
                return collapsed && buffers > 0 ? $"directo · {buffers}" : "directo";
            case SessionState.Connecting:
                return "conectando…";
            case SessionState.Failed:
                return "error";
            default:
                return "desconectado";
        }
    }

    /// <summary>"lag 12ms", "lag —" when unknown.</summary>
    public static string Lag(TimeSpan? lag)
    {
        if (lag is not { } l) return "lag —";
        return $"lag {((long)Math.Round(l.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture)}ms";
    }

    /// <summary>"TLS · UTF-8", "sin TLS · UTF-8" for a plain connection.</summary>
    public static string Transport(bool useTls) =>
        useTls ? "TLS · UTF-8" : "sin TLS · UTF-8";

    /// <summary>Status-bar entry of a buffer: ("1:#lobby", "*") when active, ("2:#dev", "+2") with unread lines.</summary>
    public static (string Label, string Suffix) BufferTab(int oneBased, Buffer b, bool active)
    {
        string label = $"{oneBased.ToString(CultureInfo.InvariantCulture)}:{b.Name}";
        if (active) return (label, "*");
        return (label, b.Unread > 0 ? $"+{b.Unread.ToString(CultureInfo.InvariantCulture)}" : "");
    }

    /// <summary>Prompt location after the nick: "@homelab:#lobby" (just "@homelab" on the server buffer, "· fuera" out of a channel).</summary>
    public static string PromptWhere(Buffer b) =>
        b.Kind == BufferKind.Server ? $"@{b.Network}"
        : b.Kind == BufferKind.Channel && !b.IsJoined ? $"@{b.Network}:{b.Name} · fuera"
        : $"@{b.Network}:{b.Name}";

    /// <summary>Status-bar away marker: "ausente", empty when not away.</summary>
    public static string Away(bool away) => away ? "ausente" : "";

    /// <summary>Tree header: "~/nova", "~/nova · ausente".</summary>
    public static string Home(string nick, bool away) => away ? $"~/{nick} · ausente" : $"~/{nick}";

    public static string NickCount(int count) => $"nicks [{count.ToString(CultureInfo.InvariantCulture)}]";

    public static string Clock(DateTimeOffset localTime) => localTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"3 líneas de historial desde 00:41" (singular for one line; no time when unknown).</summary>
    public static string HistoryDetail(int count, DateTimeOffset? sinceLocal)
    {
        string lines = count == 1 ? "1 línea de historial" : $"{count.ToString(CultureInfo.InvariantCulture)} líneas de historial";
        return sinceLocal is { } s ? $"{lines} desde {Clock(s)}" : lines;
    }

    /// <summary>Collapsed history: "── 3 líneas de historial · " (followed by the [mostrar] link).</summary>
    public static string HistoryCollapsed(int count) =>
        $"── {(count == 1 ? "1 línea" : $"{count.ToString(CultureInfo.InvariantCulture)} líneas")} de historial · ";

    /// <summary>Asked before a network and its saved settings are removed.</summary>
    public static string RemoveNetworkQuestion(string network) =>
        $"¿Eliminar la red {network}? Se borran su configuración y contraseñas guardadas.";

    /// <summary>Shown in the empty server buffer of a network that is not connected: how to connect it.</summary>
    public const string ConnectHint = "para conectar: doble clic en la red, ⋯ → conectar, o escribe /join #canal";

    /// <summary>Something needs the connection and the network is down: says how to connect.</summary>
    public const string NotConnected = "No conectado: doble clic en la red, ⋯ → conectar o /reconnect.";

    /// <summary>After disconnecting by hand (/quit, "desconectar"): how to come back.</summary>
    public const string Disconnected = "Desconectado. Para volver: /reconnect, doble clic en la red o ⋯ → conectar.";

    /// <summary>Line offered once the server accepts a /nick: saves it as the user's nick.</summary>
    public static string SaveNickOffer(string nick) => $"ahora eres {nick} · [guardar como mi nick]";

    /// <summary>Last line of /help: where support and abuse reports go.</summary>
    public const string SupportLine =
        "soporte: " + AppInfo.SupportEmail + " · " + AppInfo.SupportUrl + " · reportar abuso: /report nick [motivo]";

    /// <summary>The nick menu and Ayuda menu item that prepares an abuse report.</summary>
    public const string ReportAbuse = "reportar abuso…";

    public const string TermsTitle = "antes de empezar";

    /// <summary>The moderation notice of the first start (accepted once).</summary>
    public const string TermsText =
        "SexyIRC es un cliente: las redes y canales IRC son independientes y SexyIRC no los modera, así que puedes " +
        "encontrar contenido ofensivo.\n\n" +
        "No se tolera el contenido abusivo. Usa /ignore nick para bloquear a alguien y /report nick (o el menú " +
        "del nick) para reportar abuso; los reportes se revisan en 24 h.\n\n" +
        "soporte: " + AppInfo.SupportEmail;

    public const string NickPromptTitle = "elige tu nick";

    public const string NickPromptHint = "así te verán en todas las redes;\npuedes cambiarlo luego en ⋯ → editar";

    /// <summary>Kind column of the command palette: "canal", "privado", "red", "comando", "tema".</summary>
    public static string PaletteKind(Model.PaletteKind kind) => kind switch
    {
        Model.PaletteKind.Channel => "canal",
        Model.PaletteKind.Query => "privado",
        Model.PaletteKind.Network => "red",
        Model.PaletteKind.Command => "comando",
        _ => "tema",
    };

    /// <summary>Muted text after a palette label: "(2 sin leer)" for buffers, the detail as is for the rest.</summary>
    public static string PaletteDetail(PaletteItem item) =>
        item.Detail.Length == 0 ? ""
        : item.Kind is Model.PaletteKind.Channel or Model.PaletteKind.Query ? $"({item.Detail})"
        : item.Detail;
}
