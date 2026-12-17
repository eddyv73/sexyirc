using Tomlyn;
using Tomlyn.Model;

namespace SexyIRC.App.Model;

/// <summary>A Halloy server that was not imported, and why.</summary>
public sealed record HalloySkipped(string Name, string Reason);

/// <summary>What an import of Halloy's servers did: networks to add, servers left out, and settings not carried over.</summary>
public sealed record HalloyImportResult(
    IReadOnlyList<NetworkEntry> Added, IReadOnlyList<HalloySkipped> Skipped, IReadOnlyList<string> Notes)
{
    /// <summary>The System lines that tell the user: "Importadas N redes de Halloy: a, b", "Omitidas: x (ya existe)", notes.</summary>
    public IEnumerable<string> Summary(bool sayWhenNothingNew)
    {
        if (Added.Count > 0)
        {
            string what = Added.Count == 1 ? "Importada 1 red" : $"Importadas {Added.Count} redes";
            yield return $"{what} de Halloy: {string.Join(", ", Added.Select(n => n.Name))}";
        }
        else if (sayWhenNothingNew)
            yield return "No hay redes nuevas en Halloy.";
        if (Skipped.Count > 0)
            yield return $"Omitidas: {string.Join(", ", Skipped.Select(s => $"{s.Name} ({s.Reason})"))}";
        foreach (var note in Notes) yield return note;
    }
}

/// <summary>Halloy's config.toml could not be read as TOML.</summary>
public sealed class HalloyImportException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Imports the servers of the Halloy IRC client (<c>[servers.&lt;name&gt;]</c> in its config.toml) as SexyIRC
/// networks, never overwriting or duplicating one SexyIRC already has. UI-free; call the members that touch
/// <see cref="SessionManager"/> on the UI thread.
/// </summary>
public static class HalloyImporter
{
    /// <summary>
    /// Halloy's config file: <c>~/Library/Application Support/halloy</c> on macOS, <c>%APPDATA%\halloy</c> on Windows,
    /// <c>$XDG_CONFIG_HOME/halloy</c> (default <c>~/.config/halloy</c>) elsewhere.
    /// </summary>
    public static string DefaultConfigPath
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string dir;
            if (OperatingSystem.IsMacOS())
                dir = Path.Combine(home, "Library", "Application Support");
            else if (OperatingSystem.IsWindows())
                dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            else
                dir = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".config");
            return Path.Combine(dir, "halloy", "config.toml");
        }
    }

    /// <summary>
    /// Maps the servers in <paramref name="tomlText"/> to new entries (direct, not auto-connected); a server whose name
    /// (case-insensitive) or host and port are already in <paramref name="existing"/> is skipped. Nothing is changed.
    /// </summary>
    /// <exception cref="HalloyImportException">The text is not valid TOML.</exception>
    public static HalloyImportResult Import(string tomlText, NetworkConfig existing)
    {
        TomlTable root;
        try
        {
            root = TomlSerializer.Deserialize<TomlTable>(tomlText) ?? new TomlTable();
        }
        catch (TomlException e)
        {
            throw new HalloyImportException(e.Message, e);
        }

        var added = new List<NetworkEntry>();
        var skipped = new List<HalloySkipped>();
        var notes = new List<string>();
        if (Get<TomlTable>(root, "servers") is not { } servers)
            return new(added, skipped, notes);

        foreach (var (name, value) in servers)
        {
            if (value is not TomlTable server) continue;
            if (name.Trim().Length == 0)
            {
                skipped.Add(new($"\"{name}\"", "sin nombre"));
                continue;
            }
            if (Get<string>(server, "server") is not { Length: > 0 } host)
            {
                skipped.Add(new(name, "sin servidor"));
                continue;
            }
            bool tls = Get<bool?>(server, "use_tls") ?? true;
            long port = Get<long?>(server, "port") ?? (tls ? 6697 : 6667);
            if (port is < 1 or > 65535)
            {
                skipped.Add(new(name, "puerto no válido"));
                continue;
            }

            if (existing.Networks.Any(n => string.Equals(n.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                || added.Any(n => string.Equals(n.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                skipped.Add(new(name, "ya existe"));
                continue;
            }
            // Same host and port is the same network, unless both say who logs in and they differ: ZNC picks
            // the network by user ("admin/libera", "admin/other"). Only against what SexyIRC had, for the same reason.
            string user = Get<string>(server, "username") ?? "";
            if (existing.Networks.FirstOrDefault(n => n.Port == port
                    && string.Equals(n.Host.Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase)
                    && SameLogin(user, n.User.Trim() is { Length: > 0 } own ? own : existing.Username)) is { } same)
            {
                skipped.Add(new(name, $"mismo servidor que {same.Name}"));
                continue;
            }

            var entry = new NetworkEntry
            {
                Name = name.Trim(),
                Host = host.Trim(),
                Port = (int)port,
                UseTls = tls,
                AllowInvalidCertificate = Get<bool?>(server, "dangerously_accept_invalid_certs") ?? false,
                Autojoin = Get<TomlArray>(server, "channels") is { } channels
                    ? string.Join(" ", channels.OfType<string>().Where(c => c.Length > 0))
                    : "",
                Nick = Get<string>(server, "nickname") ?? "",
                User = user,
                RealName = Get<string>(server, "realname") ?? "",
                ServerPassword = Get<string>(server, "password") ?? "",
                AutoConnect = false,
            };
            bool passwordElsewhere = HasPasswordSource(server);
            var sasl = Get<TomlTable>(server, "sasl");
            if (sasl is not null && Get<TomlTable>(sasl, "plain") is { } plain)
            {
                entry.UseSasl = true;
                entry.SaslAccount = Get<string>(plain, "username") ?? "";
                entry.SaslPassword = Get<string>(plain, "password") ?? "";
                passwordElsewhere |= HasPasswordSource(plain);
            }
            else if (sasl is not null && Get<TomlTable>(sasl, "external") is not null)
                notes.Add($"{entry.Name}: SASL external (certificado) no se importa; configura la cuenta a mano.");
            if (passwordElsewhere)
                notes.Add($"{entry.Name}: la contraseña viene de un archivo/comando; escríbela a mano.");
            added.Add(entry);
        }
        return new(added, skipped, notes);
    }

    /// <summary>
    /// At startup: the first time a Halloy config is found (<see cref="NetworkConfig.HalloyImported"/> still false),
    /// imports its new servers, marks the config imported, saves it, and writes the summary in the active buffer (the
    /// first network's server buffer when none is active, which then becomes active). Null when it did nothing:
    /// already imported, no Halloy config, or one that cannot be read or saved (logged with <paramref name="log"/> and
    /// told in a System line; not marked, so a fixed file is imported next time).
    /// </summary>
    public static HalloyImportResult? AutoImport(SessionManager sessions, NetworkConfig config, string path,
        Action<NetworkConfig> save, Action<string, Exception>? log = null)
    {
        if (config.HalloyImported || !File.Exists(path)) return null;
        return Run(sessions, config, path, save, log, startup: true);
    }

    /// <summary>
    /// The palette's "importar redes de Halloy": imports the servers SexyIRC does not have yet and writes the summary,
    /// or why it could not, in the active buffer (the first network's server buffer when none is active).
    /// </summary>
    public static HalloyImportResult? ImportCommand(SessionManager sessions, NetworkConfig config, string path,
        Action<NetworkConfig> save, Action<string, Exception>? log = null)
    {
        if (!File.Exists(path))
        {
            Report(sessions, [$"No se encontró la configuración de Halloy en {path}."]);
            return null;
        }
        return Run(sessions, config, path, save, log, startup: false);
    }

    /// <summary>
    /// The palette's "importar redes de Halloy" in the App Sandbox, where Halloy's folder is out of reach: the user picks
    /// config.toml (<paramref name="pick"/> opens it, null when the picker was cancelled: nothing happens) and its
    /// servers are imported as by <see cref="ImportCommand"/>; a file that cannot be read is told in the active buffer.
    /// </summary>
    public static async Task<HalloyImportResult?> ImportPickedAsync(SessionManager sessions, NetworkConfig config,
        Func<Task<Stream?>> pick, Action<NetworkConfig> save, Action<string, Exception>? log = null)
    {
        string text;
        try
        {
            await using var stream = await pick();
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            text = await reader.ReadToEndAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (log ?? CrashLog.Write)("Importar redes de Halloy", e);
            Report(sessions, [$"No se pudo leer la configuración de Halloy: {e.Message}"]);
            return null;
        }
        return Run(sessions, config, () => text, save, log, startup: false);
    }

    private static HalloyImportResult? Run(SessionManager sessions, NetworkConfig config, string path,
        Action<NetworkConfig> save, Action<string, Exception>? log, bool startup) =>
        Run(sessions, config, () => File.ReadAllText(path), save, log, startup);

    private static HalloyImportResult? Run(SessionManager sessions, NetworkConfig config, Func<string> read,
        Action<NetworkConfig> save, Action<string, Exception>? log, bool startup)
    {
        log ??= CrashLog.Write;
        HalloyImportResult result;
        try
        {
            result = Import(read(), config);
        }
        catch (Exception e) when (e is HalloyImportException or IOException or UnauthorizedAccessException)
        {
            log("Importar redes de Halloy", e);
            Report(sessions, [startup
                ? $"No se pudo leer la configuración de Halloy: {e.Message}; usa Ctrl+K → importar redes de Halloy cuando la corrijas."
                : $"No se pudo leer la configuración de Halloy: {e.Message}"]);
            return null;
        }

        try
        {
            foreach (var entry in result.Added) sessions.AddNetwork(entry);
            config.HalloyImported = true;
            save(config);
        }
        catch (Exception e)
        {
            config.HalloyImported = false;             // not saved: try again next time
            log("Importar redes de Halloy: guardar", e);
            Report(sessions, [$"No se pudo guardar la configuración de SexyIRC: {e.Message}"]);
            return null;
        }
        Report(sessions, result.Summary(sayWhenNothingNew: !startup).ToList());
        return result;
    }

    // The active buffer, or the first network's server buffer (made active) when none is.
    private static void Report(SessionManager sessions, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        if ((sessions.Active ?? sessions.Sessions.FirstOrDefault()?.ServerBuffer) is not { } target) return;
        sessions.Active ??= target;
        foreach (var line in lines) Say(target, line);
    }

    private static bool SameLogin(string a, string b) =>
        a.Trim().Length == 0 || b.Trim().Length == 0 || string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    // Halloy can take a password from a file or a command instead of the config.
    private static bool HasPasswordSource(TomlTable t) => t.ContainsKey("password_file") || t.ContainsKey("password_command");

    private static T? Get<T>(TomlTable table, string key) =>
        table.TryGetValue(key, out var value) && value is T typed ? typed : default;

    private static void Say(Buffer b, string text) =>
        b.Add(new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", text, IsSelf: false, IsHistory: false, IsMention: false));
}
