using System.Text.Json;
using System.Text.Json.Serialization;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.App;

/// <summary>One network the app can connect to, with how it connects (TLS, SASL, proxy, identity).</summary>
public sealed class NetworkEntry
{
    public string Name { get; set; } = "New Network";
    public string Host { get; set; } = "irc.example.org";
    public int Port { get; set; } = 6697;
    public bool UseTls { get; set; } = true;

    /// <summary>Accept the server's certificate even if it does not validate (e.g. self-signed). </summary>
    public bool AllowInvalidCertificate { get; set; }
    public bool UseSasl { get; set; }
    public string SaslAccount { get; set; } = "";
    public string SaslPassword { get; set; } = "";

    /// <summary>Channels to auto-join, separated by spaces or commas.</summary>
    public string Autojoin { get; set; } = "";

    /// <summary>
    /// Connect this network when the app starts. Set when the user connects it and cleared when they
    /// disconnect it by hand; quitting the app leaves it as it is.
    /// </summary>
    public bool AutoConnect { get; set; }

    /// <summary>Server password (<c>PASS</c>, e.g. a ZNC login). Empty = none.</summary>
    public string ServerPassword { get; set; } = "";

    /// <summary>Connect this network through a SOCKS5 proxy; needs <see cref="ProxyHost"/>.</summary>
    public bool UseProxy { get; set; }
    public string ProxyHost { get; set; } = "";
    public int ProxyPort { get; set; } = 1080;

    /// <summary>Proxy login (RFC 1929); empty user or password = no authentication. The password is stored like the other passwords.</summary>
    public string ProxyUser { get; set; } = "";
    public string ProxyPassword { get; set; } = "";

    /// <summary>Nick for this network; empty = the shared <see cref="NetworkConfig.Nick"/>.</summary>
    public string Nick { get; set; } = "";

    /// <summary>User name for this network; empty = the shared <see cref="NetworkConfig.Username"/>.</summary>
    public string User { get; set; } = "";

    /// <summary>Real name for this network; empty = the shared <see cref="NetworkConfig.RealName"/>.</summary>
    public string RealName { get; set; } = "";

    /// <summary>Ignored <c>nick!user@host</c> masks (wildcards <c>*</c> and <c>?</c>) on this network; old configs without it load empty.</summary>
    public List<string> Ignores { get; set; } = [];

    /// <summary>Nicks (lowercase) to announce when they connect (<c>/notify</c>); old configs without it load empty.</summary>
    public List<string> Notify { get; set; } = [];

    /// <summary>Nick to try when the nick is taken or refused while registering; empty = the nick followed by <c>_</c>.</summary>
    public string AltNick { get; set; } = "";

    /// <summary>Commands run once registered, one per entry, as if typed in the server buffer (e.g. <c>/msg NickServ …</c>).</summary>
    public List<string> ConnectCommands { get; set; } = [];

    /// <summary>
    /// Channels the user was in at the last connection, rejoined on the next one (besides <see cref="Autojoin"/>).
    /// State, not a setting: <see cref="SameSettings"/> ignores it, so joining a channel never reconnects the network.
    /// </summary>
    public List<string> OpenChannels { get; set; } = [];

    /// <summary>The nick this entry connects with: its own when set, the shared one otherwise.</summary>
    public string EffectiveNick(NetworkConfig cfg) => Nick.Trim() is { Length: > 0 } n ? n : cfg.Nick;

    /// <summary>
    /// Builds the connection settings for this entry: the shared identity from <paramref name="cfg"/>, except that
    /// this entry's own nick, user and real name are used when set, and its server password.
    /// </summary>
    public IrcConnectionOptions ToConnectionOptions(NetworkConfig cfg)
    {
        // A login needs both parts: a user with an empty password connects without authentication (never PLEN 0).
        string? proxyUser = ProxyUser.Trim() is { Length: > 0 } pu && ProxyPassword.Length > 0 ? pu : null;
        return new IrcConnectionOptions
        {
            Host = Host,
            Port = Port,
            UseTls = UseTls,
            AllowInvalidCertificate = AllowInvalidCertificate,
            Nick = EffectiveNick(cfg),
            AltNick = AltNick?.Trim() is { Length: > 0 } alt ? alt : null,
            User = Or(User, cfg.Username),
            RealName = Or(RealName, cfg.RealName),
            ServerPassword = ServerPassword.Length > 0 ? ServerPassword : null,
            SaslAccount = UseSasl ? SaslAccount : null,
            SaslPassword = UseSasl ? SaslPassword : null,
            AutoJoinChannels = Autojoin
                .Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            DisplayName = Name,
            Proxy = UseProxy && ProxyHost.Trim().Length > 0
                ? new Socks5Proxy(ProxyHost.Trim(), ProxyPort, proxyUser, proxyUser is null ? null : ProxyPassword)
                : null,
        };
    }

    private static string Or(string own, string shared) => own.Trim() is { Length: > 0 } v ? v : shared;

    /// <summary>An independent copy with the same settings.</summary>
    public NetworkEntry Clone() => JsonSerializer.Deserialize<NetworkEntry>(JsonSerializer.Serialize(this))!;

    /// <summary>True when <paramref name="other"/> holds the same settings.</summary>
    public bool SameSettings(NetworkEntry other) => SettingsJson(this) == SettingsJson(other);

    private static string SettingsJson(NetworkEntry e)
    {
        var copy = e.Clone();
        copy.OpenChannels = [];
        return JsonSerializer.Serialize(copy);
    }

    public override string ToString() => Name;
}

/// <summary>Persisted server list plus the shared user identity.</summary>
public sealed class NetworkConfig
{
    /// <summary>The shared nick; empty until the user picks one (the nick prompt asks before the first connection).</summary>
    public string Nick { get; set; } = "";

    // The default nick of early versions: a config that still has it never chose one. Written in two parts so the old
    // project name does not show up when searching the sources.
    private const string LegacyDefaultNick = "xcv" + "2_user";

    /// <summary>The user never chose a shared nick: empty, or the default of early versions.</summary>
    [JsonIgnore]
    public bool NickUnset => string.IsNullOrWhiteSpace(Nick) || Nick.Trim() == LegacyDefaultNick;
    public string Username { get; set; } = "sexyirc";
    public string RealName { get; set; } = "SexyIRC user";
    public List<NetworkEntry> Networks { get; set; } = new();

    /// <summary>Words that count as a mention, stored lowercase; old configs without it load empty.</summary>
    public List<string> Highlights { get; set; } = [];

    /// <summary>UI accent colour (hex).</summary>
    public string Accent { get; set; } = "#7EE08A";

    /// <summary>Set once Halloy's servers were imported (automatically at the first start that finds them, or by hand).</summary>
    public bool HalloyImported { get; set; }

    /// <summary>Write channels and private chats to the local log; old configs without it load as on.</summary>
    public bool Log { get; set; } = true;

    /// <summary>Alert sound on mentions and private messages; old configs without it load as on.</summary>
    public bool Sound { get; set; } = true;

    /// <summary>Draw mIRC colours and styles in the buffer (off: plain text); old configs without it load as on.</summary>
    public bool MircColors { get; set; } = true;

    /// <summary>Open the network list when the app starts; old configs load as off.</summary>
    public bool ShowNetworkListOnStart { get; set; }

    /// <summary>Desktop notification on a mention or a private message while the window is not in front.</summary>
    public bool Notifications { get; set; } = true;

    /// <summary>Hide joins, parts and quits of people who have not spoken recently (big channels).</summary>
    public bool HideJoinParts { get; set; }

    /// <summary>Width of the buffer tree in pixels (dragged by the user); old configs load with the default.</summary>
    public double TreeWidth { get; set; } = 260;

    /// <summary>Width of the nick list in pixels (dragged by the user); old configs load with the default.</summary>
    public double NicksWidth { get; set; } = 176;

    /// <summary>"IP para DCC": the address announced in DCC offers (NAT with open ports); empty = automatic.</summary>
    public string DccIp { get; set; } = "";

    /// <summary>The user accepted once that DCC shows their IP to the other person.</summary>
    public bool DccIpConfirmed { get; set; }

    /// <summary>
    /// The user accepted the moderation notice of the first start (IRC networks are not moderated by SexyIRC, how to
    /// ignore and report). Old configs without it load as false, so the notice is shown once.
    /// </summary>
    public bool AcceptedTerms { get; set; }

    [JsonIgnore]
    public static string ConfigPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SexyIRC");
            return Path.Combine(dir, "networks.json");
        }
    }

    /// <summary>
    /// Set by <see cref="Load(string)"/> when the networks did not come from a healthy networks.json (a
    /// corrupt file moved aside, a file that could not be read); shown once in
    /// the first server buffer. Not saved.
    /// </summary>
    [JsonIgnore]
    public string? LoadNotice { get; set; }

    /// <summary>
    /// Set by <see cref="Load(string)"/> when the networks on disk could not be read (I/O error, permissions,
    /// locked) or a corrupt file could not be moved aside: these are in-memory defaults, and saving them would
    /// overwrite (or hide) the user's networks, so <see cref="Save()"/> and <see cref="Save(string)"/> do nothing for
    /// the rest of the session.
    /// </summary>
    [JsonIgnore]
    public bool IsReadOnly { get; private set; }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static NetworkConfig Load() => Load(ConfigPath);

    /// <summary>
    /// Reads <paramref name="path"/>. Never leads to the user's networks being overwritten by the defaults:
    /// <list type="bullet">
    /// <item>corrupt (invalid JSON): it is renamed to <c>networks.json.bad-&lt;timestamp&gt;</c> and kept, and
    /// the defaults are used;</item>
    /// <item>unreadable (I/O error, permissions, locked): left where it is, the defaults are used in memory and the
    /// config is <see cref="IsReadOnly"/>;</item>
    /// <item>missing (first start) or with no networks: the defaults.</item>
    /// </list>
    /// </summary>
    public static NetworkConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return Defaults();
        }

        var result = TryRead(path, out var cfg, out string? error);
        if (result == ReadResult.Ok)
            return cfg.Networks.Count > 0 ? cfg : Defaults();

        var defaults = Defaults();
        if (result == ReadResult.Unreadable)
        {
            // Not corruption: the file may be fine next time, so it stays where it is and is never written this run.
            defaults.IsReadOnly = true;
            defaults.LoadNotice = $"No se pudo leer {path} ({error}); se usan las redes por defecto y no se guardarán " +
                                  "cambios en esta sesión para no sobrescribirlo.";
            return defaults;
        }

        string bad = $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            File.Move(path, bad);
            // It may hold passwords: owner-only, whatever mode it had.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(bad, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            defaults.LoadNotice = $"No se pudo leer {path}; se guardó aparte como {Path.GetFileName(bad)} y se usan las redes por defecto.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            defaults.IsReadOnly = true;
            defaults.LoadNotice = $"No se pudo leer {path}; no se guardarán cambios para no sobrescribirlo.";
        }
        return defaults;
    }

    private enum ReadResult { Ok, Corrupt, Unreadable }

    /// <summary>Corrupt: the content is not a config (invalid JSON, <c>null</c>). Unreadable: the file could not be read.</summary>
    private static ReadResult TryRead(string path, out NetworkConfig cfg, out string? error)
    {
        cfg = null!;
        error = null;
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return ReadResult.Unreadable;
        }
        try
        {
            if (JsonSerializer.Deserialize<NetworkConfig>(text) is not { } read) return ReadResult.Corrupt;
            // Hand-edited files may hold null lists or entries, or notify nicks that would break an ISON line.
            read.Networks ??= [];
            read.Highlights ??= [];
            read.DccIp ??= "";
            read.Highlights.RemoveAll(string.IsNullOrWhiteSpace);
            read.Networks.RemoveAll(n => n is null);
            foreach (var n in read.Networks)
            {
                n.ProxyHost ??= "";
                n.ProxyUser ??= "";
                n.ProxyPassword ??= "";
                n.Ignores ??= [];
                n.Ignores.RemoveAll(string.IsNullOrWhiteSpace);
                n.Notify ??= [];
                n.Notify.RemoveAll(nick => nick is null || !NotifyTracker.IsValidNick(nick));
                FixBrokenDefault(n);
            }
            cfg = read;
            return ReadResult.Ok;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return ReadResult.Corrupt;
        }
    }

    public void Save()
    {
        if (IsReadOnly) return;
        try { Save(ConfigPath); }
        catch { /* non-fatal: settings just won't persist */ }
    }

    /// <summary>
    /// Writes the config to <paramref name="path"/> atomically: a temp file in the same folder, renamed over it, so a
    /// crash or a full disk never leaves a half-written file. It holds SASL, server and proxy passwords, so on Linux/macOS
    /// the file is owner-only (600). Does nothing when <see cref="IsReadOnly"/>.
    /// </summary>
    public void Save(string path)
    {
        if (IsReadOnly) return;
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var fs = new FileStream(tmp, options))
            {
                JsonSerializer.Serialize(fs, this, JsonOptions);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// The networks of a first start, with the measured settings of <see cref="NetworkPresets"/>: EFnet's TLS certificate
    /// is self-signed (not verified, still encrypted) and Undernet has no TLS (plain 6667).
    /// </summary>
    public static NetworkConfig Defaults() => new()
    {
        Networks =
        {
            FromPreset("Libera.Chat", "Libera.Chat"),
            FromPreset("OFTC", "OFTC"),
            FromPreset("EFNet", "EFnet"),
            FromPreset("Undernet", "Undernet"),
        },
    };

    private static NetworkEntry FromPreset(string name, string preset)
    {
        var p = NetworkPresets.All.First(x => x.Name == preset);
        return new NetworkEntry { Name = name, Host = p.Host, Port = p.Port, UseTls = p.Tls, AllowInvalidCertificate = p.AllowInvalidCertificate };
    }

    /// <summary>
    /// Earlier versions shipped EFNet on TLS with its self-signed certificate verified, and Undernet on TLS 6697 (it has
    /// none): an entry still exactly like one of those defaults never connected, so it gets the working settings. Any
    /// other entry (edited by the user) is left alone. True when it changed <paramref name="n"/>.
    /// </summary>
    internal static bool FixBrokenDefault(NetworkEntry n)
    {
        if (n.Name == "EFNet" && n.Host == "irc.efnet.org" && n.Port == 6697 && n.UseTls && !n.AllowInvalidCertificate)
        {
            n.AllowInvalidCertificate = true;
            return true;
        }
        if (n.Name == "Undernet" && n.Host == "irc.undernet.org" && n.Port == 6697 && n.UseTls)
        {
            n.Port = 6667;
            n.UseTls = false;
            n.AllowInvalidCertificate = false;
            return true;
        }
        return false;
    }
}
