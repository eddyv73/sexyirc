using System.Globalization;
using System.Text;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Presentation;

/// <summary>
/// What the network dialog edits, without UI: the fields as typed (ports as text) and the shared identity. <see cref="Validate"/> lists what is wrong; <see cref="Apply"/> writes the fields into an entry and
/// <see cref="ApplyIdentity"/> writes nick, user and real name into the config.
/// </summary>
public sealed class NetworkDialogModel
{
    public const string EmptyNameError = "Indica el nombre de la red.";
    public const string DuplicateNameError = "Ya hay una red con ese nombre.";
    public const string EmptyHostError = "Indica el servidor.";
    public const string PortError = "El puerto debe ir de 1 a 65535.";
    public const string SaslError = "SASL necesita cuenta y contraseña.";
    public const string EmptyProxyHostError = "indica el servidor del proxy";
    public const string ProxyPortError = "el puerto del proxy debe ir de 1 a 65535";
    public const string ProxyLoginError = "la contraseña del proxy necesita usuario";
    public const string ProxyLoginLengthError = "usuario y contraseña del proxy: máximo 255 bytes";
    public const string NickError = "Indica tu nick.";
    public const string AltNickSameError = "nick alterno: igual que el nick";

    /// <summary>Hint for <see cref="Autojoin"/>: channels, each with an optional key.</summary>
    public const string AutojoinHint = "#canal o #canal:clave, separados por espacios";

    /// <summary>A nick field that <see cref="IrcNick.Problem"/> refuses: "nick alterno: sin espacios".</summary>
    public static string NickProblemError(string field, string problem) => $"{field}: {problem}";

    /// <summary>An <see cref="Autojoin"/> item that is not a channel.</summary>
    public static string AutojoinError(string item) => $"autojoin: «{item}» no es un canal ({AutojoinHint})";

    /// <summary>A line of <see cref="ConnectCommands"/> (1-based, counting only non-empty lines) that is not a command.</summary>
    public static string ConnectCommandError(int line) => $"al conectar: la orden {line} debe empezar por /";

    private const string ChannelPrefixes = "#&+!";

    private readonly NetworkConfig _config;
    private readonly NetworkEntry? _existing;
    private readonly string[] _extraNames;

    /// <param name="config">The app config: its other networks' names must not be reused; identity comes from it.</param>
    /// <param name="existing">The network being edited (null for a new one); it is only read.</param>
    /// <param name="extraNames">Names in use that are not in <paramref name="config"/> (live <c>/connect</c> sessions); not reusable either.</param>
    public NetworkDialogModel(NetworkConfig config, NetworkEntry? existing, IEnumerable<string>? extraNames = null)
    {
        _config = config;
        _extraNames = extraNames?.ToArray() ?? [];
        _existing = existing;

        var e = existing ?? new NetworkEntry { Name = "", Host = "" };
        Name = e.Name;
        Host = e.Host;
        Port = e.Port.ToString(CultureInfo.InvariantCulture);
        UseTls = e.UseTls;
        AllowInvalidCertificate = e.AllowInvalidCertificate;
        UseSasl = e.UseSasl;
        SaslAccount = e.SaslAccount;
        SaslPassword = e.SaslPassword;
        Autojoin = e.Autojoin;
        ServerPassword = e.ServerPassword;
        UseProxy = e.UseProxy;
        ProxyHost = e.ProxyHost;
        ProxyPort = e.ProxyPort.ToString(CultureInfo.InvariantCulture);
        ProxyUser = e.ProxyUser;
        ProxyPassword = e.ProxyPassword;
        NetworkNick = e.Nick;
        NetworkUser = e.User;
        NetworkRealName = e.RealName;
        AltNick = e.AltNick;
        ConnectCommands = string.Join('\n', e.ConnectCommands);
        Nick = config.Nick;
        Username = config.Username;
        RealName = config.RealName;
    }

    /// <summary>Whether the known-network selector is offered: only when adding a network.</summary>
    public bool OffersPresets => _existing is null;

    /// <summary>
    /// Fills server, port, TLS and the invalid-certificate flag (always set, so the previous preset's is cleared) from
    /// <paramref name="preset"/>; the name too when it is empty or is another preset's name (one of your own is kept).
    /// </summary>
    public void ApplyPreset(NetworkPreset preset)
    {
        string name = Name.Trim();
        if (name.Length == 0 || NetworkPresets.All.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            Name = preset.Name;
        Host = preset.Host;
        Port = preset.Port.ToString(CultureInfo.InvariantCulture);
        UseTls = preset.Tls;
        AllowInvalidCertificate = preset.AllowInvalidCertificate;
    }

    public string Name { get; set; }
    public string Host { get; set; }
    public string Port { get; set; }
    public bool UseTls { get; set; }
    public bool AllowInvalidCertificate { get; set; }
    public bool UseSasl { get; set; }
    public string SaslAccount { get; set; }
    public string SaslPassword { get; set; }
    public string Autojoin { get; set; }

    /// <summary>Server password; optional.</summary>
    public string ServerPassword { get; set; }

    /// <summary>SOCKS5 proxy; the port is text, like <see cref="Port"/>. Empty user = no login.</summary>
    public bool UseProxy { get; set; }
    public string ProxyHost { get; set; }
    public string ProxyPort { get; set; }
    public string ProxyUser { get; set; }
    public string ProxyPassword { get; set; }

    /// <summary>This network's own nick, user and real name; optional, empty = the shared identity.</summary>
    public string NetworkNick { get; set; }
    public string NetworkUser { get; set; }
    public string NetworkRealName { get; set; }

    /// <summary>This network's nick when the nick is taken; optional, empty = the nick and <c>_</c>.</summary>
    public string AltNick { get; set; }

    /// <summary>What <see cref="AltNick"/> falls back to, shown as its placeholder: this network's nick (or the shared one) and <c>_</c>.</summary>
    public string AltNickPlaceholder => AltNickPlaceholderFor(NetworkNick, Nick);

    /// <summary><see cref="AltNickPlaceholder"/> from the two nick fields as typed.</summary>
    public static string AltNickPlaceholderFor(string? networkNick, string? nick) =>
        (networkNick?.Trim() is { Length: > 0 } own ? own : nick?.Trim() ?? "") is { Length: > 0 } n ? n + "_" : "";

    /// <summary>Commands run once connected, one per line as typed.</summary>
    public string ConnectCommands { get; set; }

    /// <summary>The non-empty lines of <see cref="ConnectCommands"/>, trimmed.</summary>
    public IReadOnlyList<string> ConnectCommandLines =>
        ConnectCommands.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The shared identity (every network without its own).</summary>
    public string Nick { get; set; }
    public string Username { get; set; }
    public string RealName { get; set; }

    /// <summary>What must be fixed before saving (empty when the fields are valid).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        string name = Name.Trim();
        if (name.Length == 0)
            errors.Add(EmptyNameError);
        else if (_config.Networks.Any(n => !ReferenceEquals(n, _existing)
                                           && string.Equals(n.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
                 || _extraNames.Any(n => string.Equals(n.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            errors.Add(DuplicateNameError);

        if (Host.Trim().Length == 0) errors.Add(EmptyHostError);
        if (ParsePort(Port) is null) errors.Add(PortError);
        foreach (string item in AutojoinItems(Autojoin))
            if (!ChannelPrefixes.Contains(item[0]))
            {
                errors.Add(AutojoinError(item));
                break;
            }
        if (UseSasl && (SaslAccount.Trim().Length == 0 || SaslPassword.Length == 0)) errors.Add(SaslError);
        if (UseProxy)
        {
            if (ProxyHost.Trim().Length == 0) errors.Add(EmptyProxyHostError);
            if (ParsePort(ProxyPort) is null) errors.Add(ProxyPortError);
            string user = ProxyUser.Trim();
            if (user.Length == 0 && ProxyPassword.Length > 0) errors.Add(ProxyLoginError);
            else if (user.Length > 0 && ProxyPassword.Length == 0) errors.Add(ProxyLoginError);
            if (Encoding.UTF8.GetByteCount(user) > 255 || Encoding.UTF8.GetByteCount(ProxyPassword) > 255)
                errors.Add(ProxyLoginLengthError);
        }

        var lines = ConnectCommandLines;
        for (int i = 0; i < lines.Count; i++)
            if (!lines[i].StartsWith('/'))
            {
                errors.Add(ConnectCommandError(i + 1));
                break;
            }

        string nick = Nick.Trim();
        if (nick.Length == 0) errors.Add(NickError);
        else if (IrcNick.Problem(nick) is { } problem) errors.Add(NickProblemError("nick", problem));
        string own = NetworkNick.Trim();
        if (own.Length > 0 && IrcNick.Problem(own) is { } ownProblem)
            errors.Add(NickProblemError("nick de esta red", ownProblem));
        string alt = AltNick.Trim();
        if (alt.Length > 0 && IrcNick.Problem(alt) is { } altProblem)
            errors.Add(NickProblemError("nick alterno", altProblem));
        else if (alt.Length > 0 && string.Equals(alt, own.Length > 0 ? own : nick, StringComparison.OrdinalIgnoreCase))
            errors.Add(AltNickSameError);
        return errors;
    }

    /// <summary>
    /// Writes the fields into <paramref name="entry"/>; settings the dialog does not show (AutoConnect) are left as they are. Ports that do not parse are left unchanged too
    /// (<see cref="Validate"/> reports them). Returns <paramref name="entry"/>.
    /// </summary>
    public NetworkEntry Apply(NetworkEntry entry)
    {
        entry.Name = Name.Trim();
        entry.Host = Host.Trim();
        entry.Port = ParsePort(Port) ?? entry.Port;
        entry.UseTls = UseTls;
        entry.AllowInvalidCertificate = AllowInvalidCertificate;
        entry.UseSasl = UseSasl;
        entry.SaslAccount = SaslAccount.Trim();
        entry.SaslPassword = SaslPassword;
        entry.Autojoin = Autojoin.Trim();
        entry.ServerPassword = ServerPassword;
        entry.UseProxy = UseProxy;
        entry.ProxyHost = ProxyHost.Trim();
        entry.ProxyPort = ParsePort(ProxyPort) ?? entry.ProxyPort;
        entry.ProxyUser = ProxyUser.Trim();
        entry.ProxyPassword = ProxyPassword;
        entry.Nick = NetworkNick.Trim();
        entry.User = NetworkUser.Trim();
        entry.RealName = NetworkRealName.Trim();
        entry.AltNick = AltNick.Trim();
        entry.ConnectCommands = [.. ConnectCommandLines];
        return entry;
    }

    /// <summary>
    /// Writes nick, user and real name into <paramref name="config"/> (an empty user or real name keeps the old one).
    /// </summary>
    public void ApplyIdentity(NetworkConfig config)
    {
        config.Nick = Keep(Nick, config.Nick);
        config.Username = Keep(Username, config.Username);
        config.RealName = Keep(RealName, config.RealName);
    }

    /// <summary>The channels of an autojoin text, split as the connection does (spaces or commas).</summary>
    private static string[] AutojoinItems(string text) =>
        text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Keep(string value, string fallback) => value.Trim() is { Length: > 0 } v ? v : fallback;

    private static int? ParsePort(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 1 and <= 65535 ? p : null;
}
