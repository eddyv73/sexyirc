using System.Globalization;
using System.Text;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Model;

public enum PaletteKind { Channel, Query, Network, Command, Theme }

public sealed record PaletteItem(PaletteKind Kind, string Label, string Detail, string Shortcut, Action Run);

/// <param name="ImportHalloy">Imports Halloy's servers; null hides the command (no Halloy config).</param>
public sealed record PaletteActions(Action<Buffer> Open, Action<NetworkSession> ToggleConnect, Action AddNetwork,
    Action<NetworkSession> EditNetwork, Action StopLocalBouncer, Action<string> SetAccent, Action<string> InsertCommand,
    Action? ImportHalloy = null, bool LogOn = true, Action? ToggleLog = null, Action? OpenLogFolder = null,
    bool SoundOn = true, Action? ToggleSound = null,
    bool MircColorsOn = true, Action? ToggleMircColors = null,
    IReadOnlyList<string>? Highlights = null, Action<string>? RemoveHighlight = null, Action? OpenNetworkList = null,
    bool NotificationsOn = true, Action? ToggleNotifications = null,
    bool HideJoinPartsOn = false, Action? ToggleHideJoinParts = null);

/// <summary>Builds and filters the entries of the Ctrl+K command palette. UI-free.</summary>
public static class PaletteSearch
{
    private static readonly (string Name, string Hex)[] Accents =
    [
        ("verde", "#7EE08A"), ("ámbar", "#FFB547"), ("azul", "#6CCFF6"), ("rosa", "#E7A0E0"),
    ];

    /// <summary>
    /// True when the palette offers to disconnect <paramref name="s"/> (its label says "desconectar"); see
    /// <see cref="NetworkSession.OffersDisconnect"/>. <see cref="PaletteActions.ToggleConnect"/> must use the same test.
    /// </summary>
    public static bool OffersDisconnect(NetworkSession s) => s.OffersDisconnect;

    /// <param name="localBouncerSupported">Overrides <see cref="LocalBouncerManager.IsSupported"/> (tests).</param>
    public static IReadOnlyList<PaletteItem> Search(SessionManager s, string query, PaletteActions actions,
        bool? localBouncerSupported = null)
    {
        var items = Build(s, actions, localBouncerSupported ?? LocalBouncerManager.IsSupported);
        query = query.Trim();
        if (query.Length == 0) return items;

        var q = Fold(query);
        return items
            .Select((item, index) => (item, index, score: Math.Max(Score(Fold(item.Label), q), DetailScore(Fold(item.Detail), q))))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
    }

    private static List<PaletteItem> Build(SessionManager s, PaletteActions a, bool bouncer)
    {
        var activeSession = s.Active is { } active
            ? s.Sessions.FirstOrDefault(x => ReferenceEquals(x.ServerBuffer, active) || x.Buffers.Contains(active))
            : null;
        // Alt/⌘+N goes to buffer N of the active network, so only its buffers show the shortcut.
        var buffers = new List<(Buffer Buffer, NetworkSession Session, int Number)>();
        foreach (var session in s.Sessions)
        {
            var n = 0;
            foreach (var b in session.Buffers)
            {
                ++n;
                buffers.Add((b, session, ReferenceEquals(session, activeSession) ? n : 0));
            }
        }

        var items = new List<PaletteItem>();
        items.AddRange(buffers.Where(x => x.Buffer.Unread > 0).Select(x => BufferItem(x.Buffer, x.Number, a)));
        items.AddRange(buffers.Where(x => x.Buffer.Unread == 0).Select(x => BufferItem(x.Buffer, x.Number, a)));

        foreach (var session in s.Sessions)
        {
            var status = session.State switch
            {
                SessionState.Connected => "conectada",
                SessionState.Connecting => "conectando",
                _ when session.RetryPending => "reconectando",
                SessionState.Failed => "error",
                _ => "desconectada",
            };
            var detail = $"{status} · {(OffersDisconnect(session) ? "desconectar" : "conectar")}";
            items.Add(new PaletteItem(PaletteKind.Network, $"{session.Entry.Name} · {session.Via}",
                detail, "", () => a.ToggleConnect(session)));
        }

        foreach (var cmd in CommandCatalog.All)
        {
            var insert = cmd.Usage.Contains(' ') ? $"/{cmd.Name} " : $"/{cmd.Name}";
            items.Add(Command(cmd.Usage, cmd.Help, () => a.InsertCommand(insert)));
        }
        if (a.OpenNetworkList is { } list)
            items.Add(new PaletteItem(PaletteKind.Command, "lista de redes", "", UiText.Mod("S"), list));
        items.Add(new PaletteItem(PaletteKind.Command, "agregar red", "", UiText.Mod("N"), a.AddNetwork));
        foreach (var session in s.Sessions)
            items.Add(Command($"editar red {session.Entry.Name}", "", () => a.EditNetwork(session)));
        if (bouncer)
            items.Add(Command("detener bouncer local", "", a.StopLocalBouncer));
        if (a.ImportHalloy is { } importHalloy)
            items.Add(Command("importar redes de Halloy", "", importHalloy));
        if (a.ToggleSound is { } toggleSound)
            items.Add(Command(a.SoundOn ? "sonido: activado" : "sonido: desactivado", a.SoundOn ? "desactivar" : "activar", toggleSound));
        if (a.ToggleNotifications is { } toggleNotifications)
            items.Add(Command(a.NotificationsOn ? "notificaciones: sí" : "notificaciones: no", a.NotificationsOn ? "desactivar" : "activar", toggleNotifications));
        if (a.ToggleHideJoinParts is { } toggleJoinParts)
            items.Add(Command(a.HideJoinPartsOn ? "ocultar entradas y salidas: sí" : "ocultar entradas y salidas: no",
                a.HideJoinPartsOn ? "mostrarlas" : "ocultarlas", toggleJoinParts));
        if (a.ToggleMircColors is { } toggleMirc)
            items.Add(Command(a.MircColorsOn ? "colores mIRC: mostrar" : "colores mIRC: quitar", a.MircColorsOn ? "quitar" : "mostrar", toggleMirc));
        if (a.Highlights is { } highlights && a.RemoveHighlight is { } removeHighlight)
            foreach (var word in highlights.ToList())
                items.Add(Command($"resaltado: {word}", "quitar", () => removeHighlight(word)));
        if (a.ToggleLog is { } toggleLog)
            items.Add(Command(a.LogOn ? "log: activado" : "log: desactivado", a.LogOn ? "desactivar" : "activar", toggleLog));
        if (a.OpenLogFolder is { } openLogFolder)
            items.Add(Command("abrir carpeta de logs", "", openLogFolder));

        foreach (var (name, hex) in Accents)
            items.Add(new PaletteItem(PaletteKind.Theme, $"tema: acento {name}", hex, "", () => a.SetAccent(hex)));
        return items;
    }

    /// <param name="number">1-based number in the active network, 0 for buffers of other networks.</param>
    private static PaletteItem BufferItem(Buffer b, int number, PaletteActions a) =>
        new(b.Kind == BufferKind.Query ? PaletteKind.Query : PaletteKind.Channel, $"{b.Name} · {b.Network}",
            b.Unread > 0 ? $"{b.Unread} sin leer" : "", UiText.BufferKey(number), () => a.Open(b));

    private static PaletteItem Command(string label, string detail, Action run) =>
        new(PaletteKind.Command, label, detail, "", run);

    /// <summary>Lower case without diacritics ("Ámbar" → "ambar"), so searches ignore accents.</summary>
    private static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// 0 = no match. Both arguments folded. A prefix match beats a substring match, which beats a subsequence match;
    /// tighter, earlier matches beat looser ones.
    /// </summary>
    private static int Score(string l, string q)
    {
        if (l.StartsWith(q, StringComparison.Ordinal)) return 10_000 - l.Length;
        var at = l.IndexOf(q, StringComparison.Ordinal);
        if (at > 0) return 5_000 - at;

        var pos = -1;
        var first = -1;
        foreach (var c in q)
        {
            pos = l.IndexOf(c, pos + 1);
            if (pos < 0) return 0;
            if (first < 0) first = pos;
        }
        return Math.Max(1, 1_000 - (pos - first) - first);
    }

    /// <summary>The detail ("desconectada · conectar", "2 sin leer") only matches as a substring, below the label.</summary>
    private static int DetailScore(string detail, string q)
    {
        var at = detail.IndexOf(q, StringComparison.Ordinal);
        return at < 0 ? 0 : Math.Max(1, 500 - at);
    }
}
