namespace SexyIRC.App.Model;

/// <param name="Usage">As typed, e.g. "/kick nick [motivo]"; shown in /help, the palette and usage errors.</param>
/// <param name="NeedsConnection">False for commands that work on the app's own state (/close, /clear, /help…).</param>
public sealed record CommandInfo(string Name, string Usage, string Help, bool NeedsConnection = true, params string[] Aliases);

/// <summary>Every slash command the prompt knows: the source of /help, the palette entries and verb lookup.</summary>
public static class CommandCatalog
{
    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new("join", "/join #canal [clave]", "entrar a un canal", true, "j"),
        new("part", "/part [#canal] [motivo]", "salir del canal", true, "leave"),
        new("cycle", "/cycle [#canal]", "salir y volver a entrar al canal"),
        new("close", "/close", "cerrar el canal o privado", false),
        new("nick", "/nick nombre", "cambiar de apodo"),
        new("msg", "/msg destino texto", "mensaje privado"),
        new("query", "/query nick [texto]", "abrir un privado", false),
        new("notice", "/notice destino texto", "enviar un aviso"),
        new("me", "/me acción", "acción"),
        new("say", "/say texto", "enviar tal cual, aunque empiece con /"),
        new("ctcp", "/ctcp nick comando", "enviar un ctcp"),
        new("whois", "/whois nick", "ver quién es un nick"),
        new("names", "/names [#canal]", "ver los nicks de un canal"),
        new("list", "/list [filtro]", "ver la lista de canales"),
        new("topic", "/topic [#canal] [texto]", "ver o cambiar el tema"),
        new("mode", "/mode [destino] [modos]", "ver o cambiar modos"),
        new("op", "/op nick…", "dar op"),
        new("deop", "/deop nick…", "quitar op"),
        new("voice", "/voice nick…", "dar voz"),
        new("devoice", "/devoice nick…", "quitar voz"),
        new("kick", "/kick nick [motivo]", "echar del canal"),
        new("ban", "/ban nick|máscara", "banear"),
        new("unban", "/unban máscara", "quitar un ban"),
        new("banlist", "/banlist [#canal]", "ver los bans del canal"),
        new("kickban", "/kickban nick [motivo]", "banear y echar"),
        new("invite", "/invite nick [#canal]", "invitar a un canal"),
        new("away", "/away [motivo]", "marcarte ausente; sin motivo, volver"),
        new("back", "/back", "dejar de estar ausente"),
        new("ignore", "/ignore [nick|máscara]", "ignorar; sin nada, lista", false),
        new("unignore", "/unignore nick|máscara", "dejar de ignorar", false),
        new("report", "/report [nick] [motivo]", "reportar abuso por correo al soporte de SexyIRC", false),
        new("notify", "/notify add|del|list nick", "avisar cuando un nick se conecta", false),
        new("highlight", "/highlight add|del|list palabra", "palabras que cuentan como mención", false),
        new("clear", "/clear", "vaciar el buffer en pantalla", false),
        new("raw", "/raw línea", "enviar una línea al servidor", true, "quote"),
        new("quit", "/quit [motivo]", "desconectar la red"),
        new("reconnect", "/reconnect", "desconectar y volver a conectar la red", false),
        new("server", "/server [host [puerto]]", "sin nada, reconectar; con host, conectar a otro servidor", false),
        new("connect", "/connect host [puerto] [-tls] [-nick n] [-join #c]", "conectar sin guardar la red", false),
        new("dcc", "/dcc send nick ruta | chat nick | list | close n | ip [dirección]", "archivos y chat directo (dcc)", false),
        new("script", "/script load|unload|reload|list [nombre]", "scripts en javascript", false),
        new("help", "/help [comando]", "esta ayuda", false),
    ];

    /// <summary>The command called <paramref name="verb"/> (name or alias, without "/", any case), or null.</summary>
    public static CommandInfo? Find(string verb) =>
        All.FirstOrDefault(c => string.Equals(c.Name, verb, StringComparison.OrdinalIgnoreCase)
                                || c.Aliases.Any(a => string.Equals(a, verb, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The first line of /help: the handful of things a newcomer needs.</summary>
    public const string FirstSteps =
        "primeros pasos: /join #canal · /msg nick texto · /nick nuevo · /list · /quit · conectar: doble clic en la red";

    /// <summary>The groups /help shows, in order; every command is in exactly one.</summary>
    public static IReadOnlyList<(string Group, string[] Names)> Groups { get; } =
    [
        ("chat", ["msg", "query", "notice", "me", "say", "ctcp", "away", "back"]),
        ("canal", ["join", "part", "cycle", "topic", "names", "list", "close", "clear"]),
        ("operador", ["mode", "op", "deop", "voice", "devoice", "kick", "ban", "unban", "kickban", "banlist", "invite"]),
        ("red", ["nick", "whois", "reconnect", "server", "connect", "quit", "raw"]),
        ("otros", ["ignore", "unignore", "report", "notify", "highlight", "dcc", "script", "help"]),
    ];

    /// <summary>What /help writes: <see cref="FirstSteps"/>, then one line per group; the last one says how to see one command.</summary>
    public static IReadOnlyList<string> HelpLines()
    {
        var lines = new List<string> { FirstSteps };
        lines.AddRange(Groups.Select(g => $"{g.Group}: {string.Join(", ", g.Names.Select(n => "/" + n))}"));
        lines[^1] += " · /help comando para ver uno";
        return lines;
    }
}
