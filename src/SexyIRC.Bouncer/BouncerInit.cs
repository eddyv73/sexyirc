using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Bouncer;

/// <summary>
/// Values given to <c>sexyirc-bouncer init</c> on the command line; whatever is missing is asked. Passwords are never
/// flags (they would show in <c>ps</c> and the shell history): they are asked, or read from standard input.
/// </summary>
internal sealed record InitOptions
{
    public string? ListenAddress { get; init; }
    public int? ListenPort { get; init; }
    public string? User { get; init; }
    public string? NetworkName { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public bool? Tls { get; init; }
    public string? Nick { get; init; }
    public string? Channels { get; init; }
    /// <summary>Empty string: no SASL (<c>--no-sasl</c>).</summary>
    public string? SaslAccount { get; init; }
    public bool Force { get; init; }
    /// <summary>Take the default of everything not given instead of asking; only passwords are read (from stdin).</summary>
    public bool Defaults { get; init; }

    internal const string Flags = """
          init options (anything missing is asked; with stdin redirected, one answer per line):
            --listen <address>       listen address (default 0.0.0.0)
            --listen-port <port>     listen port (default 6697)
            --user <name>            bouncer login user
            --network <name>         name of the first network
            --host <host>            IRC server of the first network
            --port <port>            its port (default 6697)
            --tls | --no-tls         TLS to the server (default on)
            --nick <nick>            your nick there
            --channels <#a,#b>       channels to join
            --sasl-account <name>    SASL account (its password is asked) | --no-sasl
            --defaults               ask nothing but passwords: defaults for what is not given
            --force                  overwrite an existing config (the certificate is kept)
        """;

    /// <summary>Applies one init flag at <paramref name="i"/> (advancing past its value); false when it is not one.</summary>
    internal static bool TryParse(string[] args, ref int i, ref InitOptions options)
    {
        string a = args[i];
        string Value(ref int j)
        {
            if (++j >= args.Length || args[j].Length == 0) throw new CliUsageException($"{a} needs a value.");
            return args[j];
        }
        int PortValue(ref int j)
        {
            string v = Value(ref j);
            return int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 1 and <= 65535
                ? p
                : throw new CliUsageException($"{a}: not a port: {v}");
        }

        switch (a)
        {
            case "--listen": options = options with { ListenAddress = Value(ref i) }; return true;
            case "--listen-port": options = options with { ListenPort = PortValue(ref i) }; return true;
            case "--user": options = options with { User = Value(ref i) }; return true;
            case "--network": options = options with { NetworkName = Value(ref i) }; return true;
            case "--host": options = options with { Host = Value(ref i) }; return true;
            case "--port": options = options with { Port = PortValue(ref i) }; return true;
            case "--tls": options = options with { Tls = true }; return true;
            case "--no-tls": options = options with { Tls = false }; return true;
            case "--nick": options = options with { Nick = Value(ref i) }; return true;
            case "--channels": options = options with { Channels = Value(ref i) }; return true;
            case "--sasl-account": options = options with { SaslAccount = Value(ref i) }; return true;
            case "--no-sasl": options = options with { SaslAccount = "" }; return true;
            case "--force": options = options with { Force = true }; return true;
            case "--defaults": options = options with { Defaults = true }; return true;
            default: return false;
        }
    }
}

/// <summary>
/// <c>sexyirc-bouncer init</c>: asks for (or takes from flags) the listen address, the login and the first network,
/// writes the config (mode 600), creates the certificate and prints what to enter in a client.
/// <c>sexyirc-bouncer fingerprint</c>: prints the certificate fingerprint of a configured bouncer.
/// </summary>
internal static class BouncerInit
{
    private const int Attempts = 3;

    public static int Init(string configPath, InitOptions options, CliConsole console)
    {
        string fullPath = Path.GetFullPath(configPath);
        if (File.Exists(fullPath) && !options.Force)
        {
            console.Error.WriteLine($"sexyirc-bouncer: {fullPath} already exists; add --force to overwrite it " +
                                    "(the certificate, history and state are kept).");
            return 1;
        }

        BouncerConfig config;
        try
        {
            config = Ask(options, new Prompter(console, options.Defaults));
            BouncerHost.Validate(config);
        }
        catch (CliUsageException e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: {e.Message}");
            return 2;
        }
        catch (BouncerConfigException e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: {e.Message}");
            return 2;
        }

        string dir = Path.GetDirectoryName(fullPath)!;
        string fingerprint;
        try
        {
            config.Save(fullPath);
            using var cert = BouncerCertificate.LoadOrCreate(dir);
            fingerprint = CertificatePinning.Fingerprint(cert);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or System.Security.Cryptography.CryptographicException)
        {
            console.Error.WriteLine($"sexyirc-bouncer: cannot write the config: {e.Message}");
            return 1;
        }

        PrintSummary(console.Out, fullPath, BouncerCertificate.PfxPath(dir), fingerprint, config);
        return 0;
    }

    /// <summary>Prints the fingerprint of the certificate next to <paramref name="configPath"/>; it is never created here.</summary>
    public static int Fingerprint(string configPath, CliConsole console)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        string pfx = BouncerCertificate.PfxPath(dir);
        if (!File.Exists(pfx))
        {
            console.Error.WriteLine($"sexyirc-bouncer: no certificate at {pfx}; run \"sexyirc-bouncer init\" " +
                                    "(or start the bouncer once) to create it.");
            return 1;
        }
        try
        {
            using var cert = BouncerCertificate.LoadOrCreate(dir);
            console.Out.WriteLine(CertificatePinning.Fingerprint(cert));
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or System.Security.Cryptography.CryptographicException)
        {
            console.Error.WriteLine($"sexyirc-bouncer: cannot read {pfx}: {e.Message}");
            return 1;
        }
    }

    private static BouncerConfig Ask(InitOptions o, Prompter p)
    {
        string listen = o.ListenAddress ?? p.Ask("Listen address (0.0.0.0 = every interface)", "--listen", "0.0.0.0", ValidAddress);
        ValidAddress(listen, "--listen");
        int listenPort = o.ListenPort ?? p.AskPort("Listen port", "--listen-port", 6697);
        string user = o.User ?? p.Ask("Bouncer user (the login of your clients)", "--user", DefaultUser(), ValidName);
        ValidName(user, "--user");
        string password = p.Secret("Bouncer password");

        string host = o.Host ?? p.Ask("IRC server of your first network (e.g. irc.libera.chat)", "--host", null, NotEmpty);
        NotEmpty(host, "--host");
        int port = o.Port ?? p.AskPort("Server port", "--port", 6697);
        bool tls = o.Tls ?? p.YesNo("Use TLS", "--tls", port != 6667);
        string name = o.NetworkName ?? p.Ask("Network name (part of the login, e.g. libera)", "--network", NetworkNameFor(host), ValidName);
        ValidName(name, "--network");
        string nick = o.Nick ?? p.Ask("Your nick on that network", "--nick", user, ValidName);
        ValidName(nick, "--nick");
        string channels = o.Channels ?? p.Ask("Channels to join (e.g. #a,#b; empty for none)", "--channels", "", null);
        string sasl = o.SaslAccount ?? p.Ask("SASL account (empty for none)", "--sasl-account", "", null);
        SaslConfig? saslConfig = sasl.Length > 0
            ? new SaslConfig { Account = sasl, Password = p.Secret($"SASL password for {sasl}") }
            : null;

        return new BouncerConfig
        {
            Listen = new ListenConfig { Address = listen, Port = listenPort },
            User = user,
            PasswordHash = PasswordHasher.Hash(password),
            Networks =
            [
                new BouncerNetwork
                {
                    Name = name,
                    Host = host,
                    Port = port,
                    Tls = tls,
                    Nick = nick,
                    User = nick,
                    RealName = nick,
                    Sasl = saslConfig,
                    Channels = channels.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(c => c[0] is '#' or '&' or '+' or '!' ? c : "#" + c)
                        .ToList(),
                },
            ],
        };
    }

    private static void NotEmpty(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new CliUsageException($"{what} must not be empty.");
    }

    private static void ValidName(string value, string what)
    {
        NotEmpty(value, what);
        if (value.Any(c => c is '/' or '@' || char.IsWhiteSpace(c)))
            throw new CliUsageException($"{what} must not contain '/', '@' or spaces: {value}");
    }

    private static void ValidAddress(string value, string what)
    {
        if (!IPAddress.TryParse(value, out _))
            throw new CliUsageException($"{what} is not an IP address: {value}");
    }

    /// <summary>The login name of this account when it is usable as the bouncer user, else none.</summary>
    private static string? DefaultUser()
    {
        string name = Environment.UserName;
        return name.Length > 0 && !name.Any(c => c is '/' or '@' || char.IsWhiteSpace(c)) && name != "root" ? name : null;
    }

    /// <summary><c>irc.libera.chat</c> → <c>libera</c>; <c>homelab</c> → <c>homelab</c>.</summary>
    internal static string NetworkNameFor(string host)
    {
        var labels = host.Trim().ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0 || IPAddress.TryParse(host, out _)) return "irc";
        var useful = labels.Where(l => l is not ("irc" or "chat" or "www")).ToList();
        string name = useful.Count > 1 ? useful[^2] : useful.Count == 1 ? useful[0] : labels[0];
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return name.Length > 0 ? name : "irc";
    }

    private static void PrintSummary(TextWriter w, string configPath, string pfxPath, string fingerprint, BouncerConfig config)
    {
        var net = config.Networks[0];
        w.WriteLine($"Wrote {configPath} (mode 600)");
        w.WriteLine($"Certificate: {pfxPath}");
        w.WriteLine($"Fingerprint: {fingerprint}");
        w.WriteLine();
        w.WriteLine("In SexyIRC: + agregar red (Alt+N / Cmd+N), tab [bouncer remoto]:");
        w.WriteLine($"  host:        {HostHint(config.Listen.Address)}");
        w.WriteLine($"  port:        {config.Listen.Port.ToString(CultureInfo.InvariantCulture)}");
        w.WriteLine($"  user:        {config.User}/{net.Name}@laptop   (\"laptop\": any name for that device)");
        w.WriteLine("  password:    the bouncer password you just chose");
        w.WriteLine($"  fingerprint: {fingerprint}");
        w.WriteLine("               (shown on the first connection: accept it only if it matches)");
        w.WriteLine();
        w.WriteLine("Start the bouncer:  sexyirc-bouncer run");
        w.WriteLine("Or as a service, see https://github.com/eddyv73/sexyirc/blob/main/docs/bouncer.md");
    }

    /// <summary>What a client on the LAN should use to reach this machine.</summary>
    private static string HostHint(string listen)
    {
        if (IPAddress.TryParse(listen, out var ip) && IPAddress.IsLoopback(ip)) return listen + " (this machine only)";
        if (IPAddress.TryParse(listen, out ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)) return listen;
        string host = Dns.GetHostName();
        if (!host.Contains('.', StringComparison.Ordinal)) host += ".local";
        var addresses = LanAddresses();
        return addresses.Count == 0 ? host : $"{host}  or  {string.Join("  or  ", addresses)}";
    }

    private static List<string> LanAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)
                            && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal)) // link-local: unreachable
                .Select(a => a.ToString())
                .Distinct()
                .Take(3)
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>
    /// Asks on stderr and reads stdin. In a terminal a bad answer is asked again (3 tries) and passwords are hidden and
    /// asked twice; with stdin redirected each answer is one line, an empty line or the end of input takes the default
    /// and a bad answer fails at once.
    /// </summary>
    private sealed class Prompter(CliConsole console, bool defaults)
    {
        public string Ask(string question, string flag, string? fallback, Action<string, string>? validate)
        {
            if (defaults)
            {
                if (fallback is null) throw new CliUsageException($"{flag} is required with --defaults.");
                validate?.Invoke(fallback, flag);
                return fallback;
            }
            for (int attempt = 1; ; attempt++)
            {
                console.Error.Write(fallback is { Length: > 0 } ? $"{question} [{fallback}]: " : $"{question}: ");
                string? line = console.In.ReadLine();
                if (line is null) console.Error.WriteLine();
                string value = string.IsNullOrWhiteSpace(line) ? fallback ?? "" : line.Trim();
                try
                {
                    if (validate is not null) validate(value, question);
                    return value;
                }
                catch (CliUsageException e) when (console.InputIsTerminal && line is not null && attempt < Attempts)
                {
                    console.Error.WriteLine(e.Message);
                }
            }
        }

        public int AskPort(string question, string flag, int fallback)
        {
            string answer = Ask(question, flag, fallback.ToString(CultureInfo.InvariantCulture), (v, what) =>
            {
                if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p is < 1 or > 65535)
                    throw new CliUsageException($"{what}: not a port: {v}");
            });
            return int.Parse(answer, CultureInfo.InvariantCulture);
        }

        public bool YesNo(string question, string flag, bool fallback)
        {
            if (defaults) return fallback;
            string answer = Ask(question + (fallback ? " (Y/n)" : " (y/N)"), flag, null, (v, what) =>
            {
                if (v.Length > 0 && !IsYes(v) && !IsNo(v)) throw new CliUsageException($"{what}: answer y or n.");
            });
            return answer.Length == 0 ? fallback : IsYes(answer);
        }

        private static bool IsYes(string v) => v.Equals("y", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase);
        private static bool IsNo(string v) => v.Equals("n", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase);

        public string Secret(string question)
        {
            if (!console.InputIsTerminal)
            {
                console.Error.Write($"{question}: ");
                string? line = console.In.ReadLine();
                console.Error.WriteLine();
                if (string.IsNullOrEmpty(line)) throw new CliUsageException($"{question} must not be empty.");
                return line;
            }
            for (int attempt = 1; attempt <= Attempts; attempt++)
            {
                string first = BouncerCli.ReadPasswordFromTerminal(console.Error, $"{question}: ");
                if (first.Length == 0)
                {
                    console.Error.WriteLine("It must not be empty.");
                    continue;
                }
                if (BouncerCli.ReadPasswordFromTerminal(console.Error, $"{question} (again): ") == first) return first;
                console.Error.WriteLine("They do not match, try again.");
            }
            throw new CliUsageException($"{question}: no matching password given.");
        }
    }
}
