namespace SexyIRC.App.Presentation;

/// <summary>
/// One entry of a nick's context menu: runs <see cref="Command"/> as if typed in the channel, opens a query
/// (<see cref="OpenQuery"/>), copies the nick (<see cref="CopyNick"/>), or holds <see cref="Children"/>. A null header
/// is a separator.
/// </summary>
public sealed record NickMenuEntry(string? Header, string? Command = null, bool OpenQuery = false, bool CopyNick = false,
    bool IsEnabled = true, IReadOnlyList<NickMenuEntry>? Children = null)
{
    public static readonly NickMenuEntry Separator = new((string?)null);
}

/// <summary>The nick menu (right click): privado, whois, copiar, the operator submenu (only usable as op), CTCP, ignorar and reportar abuso.</summary>
public static class NickMenu
{
    /// <param name="row">The nick right-clicked.</param>
    /// <param name="iAmOp">The user is an operator of the channel (the operator actions are greyed otherwise).</param>
    public static IReadOnlyList<NickMenuEntry> For(NickRow row, bool iAmOp)
    {
        string n = row.Nick;
        if (row.IsSelf)
            return [new($"{n} (tú)", IsEnabled: false), NickMenuEntry.Separator, new("whois", $"/whois {n}"), new("copiar nick", CopyNick: true)];

        return
        [
            new(n, IsEnabled: false),
            NickMenuEntry.Separator,
            new("abrir privado", OpenQuery: true),
            new("whois", $"/whois {n}"),
            new("copiar nick", CopyNick: true),
            NickMenuEntry.Separator,
            new("operador", IsEnabled: iAmOp, Children:
            [
                row.IsOp ? new("quitar op", $"/deop {n}") : new("dar op", $"/op {n}"),
                row.IsVoice ? new("quitar voz", $"/devoice {n}") : new("dar voz", $"/voice {n}"),
                NickMenuEntry.Separator,
                new("echar", $"/kick {n}"),
                new("banear", $"/ban {n}"),
                new("banear y echar", $"/kickban {n}"),
            ]),
            new("ctcp", Children:
            [
                new("versión", $"/ctcp {n} VERSION"),
                new("ping", $"/ctcp {n} PING"),
                new("hora", $"/ctcp {n} TIME"),
            ]),
            NickMenuEntry.Separator,
            new("ignorar", $"/ignore {n}"),
            new(UiText.ReportAbuse, $"/report {n}"),
        ];
    }
}
