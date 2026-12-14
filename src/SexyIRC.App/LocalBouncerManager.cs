using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.App;

/// <summary>What to do with the local bouncer after writing its config.</summary>
public enum LocalBouncerAction { None, Start, Reload, Stop }

/// <summary>What <see cref="LocalBouncerManager.Refresh"/> did, and the bouncer's own error when it rejected the reload.</summary>
public sealed record LocalBouncerRefresh(LocalBouncerAction Action, string? ReloadError = null)
{
    /// <summary>The line for the server buffer, or null when there is nothing to tell.</summary>
    public string? Message(string logPath) =>
        Action == LocalBouncerAction.Stop ? "bouncer local detenido: ya no quedan redes que lo usen"
        : ReloadError is not null ? $"el bouncer local no aplicó los cambios ({ReloadError}); revisa {logPath}"
        : null;
}

/// <summary>Every port of <see cref="LocalBouncerManager.FirstPort"/>–<see cref="LocalBouncerManager.LastPort"/> is taken.</summary>
public sealed class LocalBouncerPortsBusyException(string message) : Exception(message);

/// <summary>
/// The "local bouncer" option (Linux/macOS): generates the config of an <c>sexyirc-bouncer</c> on this machine,
/// starts it as a detached background process that outlives the app, reloads (SIGHUP) or stops it, and builds the loopback
/// connection entries that go through it.
/// </summary>
public sealed class LocalBouncerManager(string configDir, string binaryPath)
{
    public const string BinaryName = "sexyirc-bouncer";
    internal const string PidFileName = "bouncer.pid";
    private const string ClientName = "sexyirc";
    private const string LoopbackAddress = "127.0.0.1";
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PortProbeTimeout = TimeSpan.FromMilliseconds(500);
    /// <summary>How long <see cref="Refresh"/> waits for the bouncer to log the outcome of a reload.</summary>
    internal static readonly TimeSpan ReloadOutcomeWait = TimeSpan.FromSeconds(5);

    /// <summary>Range searched for a free loopback port when the configured one is taken by another program.</summary>
    public const int FirstPort = 6698;
    public const int LastPort = 6710;

    // Lines the bouncer writes to its log after a SIGHUP (BouncerCli / BouncerHost).
    internal const string ReloadedMarker = "Reloaded: ";
    internal const string ReloadFailedMarker = "sexyirc-bouncer: reload failed";

    /// <summary>Serialises writing the config and starting or reloading the local bouncer within the app.</summary>
    internal static readonly SemaphoreSlim ConfigLock = new(1, 1);

    public static bool IsSupported => !OperatingSystem.IsWindows();

    public static string DefaultConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "sexyirc-bouncer-local");

    public string ConfigDir { get; } = configDir;
    public string ConfigPath => Path.Combine(ConfigDir, "bouncer.json");
    public string LogPath => Path.Combine(ConfigDir, "bouncer.log");
    private string PidPath => Path.Combine(ConfigDir, PidFileName);

    /// <summary>
    /// The bouncer binary: <c>$SEXYIRC_BOUNCER_BINARY</c> when set (development runs), otherwise
    /// <c>sexyirc-bouncer</c> next to the app. Null when it does not exist.
    /// </summary>
    public static string? FindBinary()
    {
        if (Environment.GetEnvironmentVariable("SEXYIRC_BOUNCER_BINARY") is { Length: > 0 } fromEnv)
            return File.Exists(fromEnv) ? Path.GetFullPath(fromEnv) : null;
        string nextToApp = Path.Combine(AppContext.BaseDirectory, BinaryName);
        return File.Exists(nextToApp) ? nextToApp : null;
    }

    /// <summary>
    /// Writes the bouncer config for the networks marked "use local bouncer": listening on 127.0.0.1:Port,
    /// user = the app nick, password hash of <see cref="LocalBouncerSettings.Password"/> (generated if empty).
    /// The file is only rewritten when its content changes; the existing hash is kept while the password still
    /// matches it, so unchanged settings produce an identical file.
    /// </summary>
    /// <returns>True when the config on disk changed (a running bouncer needs a reload).</returns>
    public bool WriteConfig(NetworkConfig app)
    {
        app.LocalBouncer.EnsurePassword();
        string? existing = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : null;
        string? oldHash = null;
        if (existing is not null)
        {
            try { oldHash = BouncerConfig.Load(ConfigPath).PasswordHash; }
            catch (BouncerConfigException) { }
        }

        var names = NetworkNames(app);
        var config = new BouncerConfig
        {
            Listen = new ListenConfig { Address = LoopbackAddress, Port = app.LocalBouncer.Port },
            User = Sanitize(app.Nick),
            PasswordHash = oldHash is not null && PasswordHasher.Verify(app.LocalBouncer.Password, oldHash)
                ? oldHash
                : PasswordHasher.Hash(app.LocalBouncer.Password),
            Networks = app.Networks.Where(n => n.UseLocalBouncer).Select(n => new BouncerNetwork
            {
                Name = names[n],
                Host = n.Host,
                Port = n.Port,
                Tls = n.UseTls,
                AllowInvalidCertificate = n.AllowInvalidCertificate,
                Nick = app.Nick,
                User = app.Username,
                RealName = app.RealName,
                Sasl = n.UseSasl ? new SaslConfig { Account = n.SaslAccount, Password = n.SaslPassword } : null,
                Channels = n.Autojoin
                    .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList(),
            }).ToList(),
        };

        // Serialize next to the target (same 600 mode), then keep it only if it differs.
        OwnerOnly.CreateDirectory(ConfigDir);
        string temp = ConfigPath + ".new";
        File.Delete(temp);
        config.Save(temp);
        if (existing is not null && File.ReadAllText(temp) == existing)
        {
            File.Delete(temp);
            return false;
        }
        File.Move(temp, ConfigPath, overwrite: true);
        return true;
    }

    /// <summary>The pid file names a live bouncer process and its loopback port accepts TCP connections.</summary>
    public bool IsRunning() => IsProcessAlive() && AcceptsConnections(ListenPort());

    /// <summary>The pid file names a live bouncer process (it may still be starting up).</summary>
    public bool IsProcessAlive() => ReadPid() is { } pid && IsBouncerProcess(pid);

    /// <summary>
    /// Decides on process liveness, not on the port: a live bouncer that is slow to answer must still be
    /// reloaded when its config changed, otherwise it would keep the old config.
    /// </summary>
    public static LocalBouncerAction Decide(bool processAlive, bool configChanged) =>
        !processAlive ? LocalBouncerAction.Start
        : configChanged ? LocalBouncerAction.Reload
        : LocalBouncerAction.None;

    /// <summary>
    /// Set by <see cref="EnsureStarted"/> when the configured port was taken by another program and the bouncer moved
    /// to another one (already saved in <see cref="LocalBouncerSettings.Port"/>): the line to show the user.
    /// </summary>
    public string? PortNotice { get; private set; }

    /// <summary>
    /// Writes the config and starts or reloads the bouncer as <see cref="Decide"/> says. Before starting it, a port
    /// taken by another program is replaced with the first free one of <see cref="FirstPort"/>–<see cref="LastPort"/>
    /// (see <see cref="PortNotice"/>).
    /// </summary>
    /// <exception cref="LocalBouncerPortsBusyException">The bouncer is not running and no port of the range is free.</exception>
    public LocalBouncerAction EnsureStarted(NetworkConfig app)
    {
        PortNotice = null;
        bool alive = IsProcessAlive();
        if (!alive) PortNotice = MoveOffBusyPort(app.LocalBouncer);
        bool changed = WriteConfig(app);
        var action = Decide(alive, changed);
        if (action == LocalBouncerAction.Start) Start();
        else if (action == LocalBouncerAction.Reload) Reload();
        return action;
    }

    /// <summary>
    /// Keeps <see cref="LocalBouncerSettings.Port"/> when it can be bound on 127.0.0.1; otherwise switches it to the
    /// first free port of the range and returns the notice for the user (null when nothing changed).
    /// </summary>
    internal string? MoveOffBusyPort(LocalBouncerSettings settings)
    {
        int old = settings.Port;
        if (IsPortFree(old)) return null;
        for (int port = FirstPort; port <= LastPort; port++)
        {
            if (port == old || !IsPortFree(port)) continue;
            settings.Port = port;
            return $"el puerto {old} estaba ocupado; el bouncer local usa {port}";
        }
        throw new LocalBouncerPortsBusyException(
            $"el puerto {old} y los puertos {FirstPort}–{LastPort} están ocupados; cierra el programa que los usa");
    }

    /// <summary>
    /// After a network edit or removal: with no local network left a live bouncer is stopped (a bouncer refuses a
    /// config without networks, so a reload would leave it connected); otherwise a live bouncer whose config changed
    /// is reloaded. A stopped one stays stopped (the next local connect starts it).
    /// </summary>
    public static LocalBouncerAction DecideRefresh(bool processAlive, bool configChanged, bool hasNetworks = true) =>
        !processAlive ? LocalBouncerAction.None
        : !hasNetworks ? LocalBouncerAction.Stop
        : configChanged ? LocalBouncerAction.Reload
        : LocalBouncerAction.None;

    /// <summary>
    /// Rewrites the config from <paramref name="app"/> and reloads or stops the bouncer as <see cref="DecideRefresh"/>
    /// says, so it does not keep an edited or removed network until the next connect. After a reload it waits (up to
    /// <see cref="ReloadOutcomeWait"/>) for the bouncer to log the outcome and returns its error if it rejected it.
    /// </summary>
    public LocalBouncerRefresh Refresh(NetworkConfig app)
    {
        bool changed = WriteConfig(app);
        bool hasNetworks = app.Networks.Any(n => n.UseLocalBouncer);
        var action = DecideRefresh(IsProcessAlive(), changed, hasNetworks);
        switch (action)
        {
            case LocalBouncerAction.Stop:
                Stop();
                return new LocalBouncerRefresh(action);
            case LocalBouncerAction.Reload:
                return new LocalBouncerRefresh(action, ReloadAndWait(ReloadOutcomeWait));
            default:
                return new LocalBouncerRefresh(action);
        }
    }

    /// <summary>
    /// Sends SIGHUP and reads what the bouncer appends to its log: null once it logs the reload as applied (or nothing
    /// within <paramref name="wait"/>: no news is not reported as a failure), its error when it rejected the config.
    /// </summary>
    internal string? ReloadAndWait(TimeSpan wait)
    {
        long offset = LogLength();
        Reload();
        var sw = Stopwatch.StartNew();
        while (true)
        {
            foreach (string line in LogLinesFrom(offset))
            {
                if (line.StartsWith(ReloadedMarker, StringComparison.Ordinal)) return null;
                int at = line.IndexOf(ReloadFailedMarker, StringComparison.Ordinal);
                if (at >= 0) return line[(at + "sexyirc-bouncer: ".Length)..].Trim();
            }
            if (sw.Elapsed >= wait) return null;
            Thread.Sleep(50);
        }
    }

    private long LogLength()
    {
        try { return File.Exists(LogPath) ? new FileInfo(LogPath).Length : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Complete lines of the log after byte <paramref name="offset"/> (a log that shrank is read whole).</summary>
    private List<string> LogLinesFrom(long offset)
    {
        try
        {
            if (!File.Exists(LogPath)) return [];
            using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (offset > fs.Length) offset = 0;
            fs.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(fs);
            string text = reader.ReadToEnd();
            int end = text.LastIndexOf('\n');
            return end < 0 ? [] : text[..end].Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Polls <see cref="IsRunning"/> until it is true or <paramref name="timeout"/> passes.</summary>
    public async Task<bool> WaitUntilRunningAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (await Task.Run(IsRunning).ConfigureAwait(false)) return true;
            if (sw.Elapsed >= timeout) return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Launches the bouncer in the background (output appended to <c>bouncer.log</c>) so it keeps running after the
    /// app exits. Does not wait for it to listen; see <see cref="WaitUntilRunningAsync"/>. A bouncer process that is
    /// already alive is left alone.
    /// </summary>
    /// <remarks>
    /// Not through <c>nohup</c>: it would leave SIGHUP ignored, and .NET does not handle a signal ignored at start,
    /// so <see cref="Reload"/> would do nothing. A hangup reaching the bouncer just reloads it, it does not stop it.
    /// </remarks>
    public void Start()
    {
        if (IsProcessAlive()) return;
        OwnerOnly.CreateDirectory(ConfigDir);
        var psi = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = ConfigDir,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("exec \"$0\" run --config \"$1\" </dev/null >>\"$2\" 2>&1 &");
        psi.ArgumentList.Add(binaryPath);
        psi.ArgumentList.Add(ConfigPath);
        psi.ArgumentList.Add(LogPath);
        using var shell = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start /bin/sh");
        shell.WaitForExit();
    }

    /// <summary>
    /// Asks the bouncer to shut down with SIGTERM (it QUITs the networks, saves its state and removes its pid
    /// file), waits up to 5 s, and only then kills it.
    /// </summary>
    public void Stop()
    {
        if (ReadPid() is not { } pid) return;
        if (!IsBouncerProcess(pid))
        {
            TryDelete(PidPath); // stale: the process is gone (or the pid now belongs to something else)
            return;
        }

        Signal(pid, SigTerm);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < StopTimeout && IsBouncerProcess(pid))
            Thread.Sleep(100);

        if (IsBouncerProcess(pid))
        {
            Signal(pid, SigKill);
            sw.Restart();
            while (sw.Elapsed < StopTimeout && IsBouncerProcess(pid))
                Thread.Sleep(100);
            TryDelete(PidPath); // a killed bouncer cannot remove its own pid file
        }
    }

    /// <summary>
    /// Asks the running bouncer to re-read its config with SIGHUP: only added, removed or changed networks are
    /// (dis)connected, the others stay up. Without a running bouncer it is started instead.
    /// </summary>
    public void Reload()
    {
        if (ReadPid() is { } pid && IsBouncerProcess(pid)) Signal(pid, SigHup);
        else Start();
    }

    /// <summary>SHA-256 fingerprint of the bouncer certificate (created now if the bouncer has not run yet).</summary>
    public string Fingerprint()
    {
        using var cert = BouncerCertificate.LoadOrCreate(ConfigDir);
        return CertificatePinning.Fingerprint(cert);
    }

    /// <summary>
    /// A bouncer connection entry for <paramref name="network"/>: TLS to 127.0.0.1:Port as
    /// <c>&lt;nick&gt;/&lt;network&gt;@sexyirc</c>, with the local certificate already pinned.
    /// </summary>
    public NetworkEntry EntryFor(NetworkEntry network, NetworkConfig app)
    {
        string name = NetworkNames(app).TryGetValue(network, out var n) ? n : Sanitize(network.Name);
        return new NetworkEntry
        {
            Name = network.Name,
            Host = network.Host,
            Port = network.Port,
            UseTls = network.UseTls,
            Autojoin = network.Autojoin,
            UseLocalBouncer = true,
            ViaBouncer = true,
            BouncerHost = LoopbackAddress,
            BouncerPort = app.LocalBouncer.Port,
            BouncerUser = $"{Sanitize(app.Nick)}/{name}@{ClientName}",
            BouncerPassword = app.LocalBouncer.Password,
            BouncerFingerprint = Fingerprint(),
        };
    }

    /// <summary>
    /// Bouncer-side names of the marked networks: sanitized (they are part of the login
    /// <c>user/network@client</c>) and made unique with a numeric suffix.
    /// </summary>
    private static Dictionary<NetworkEntry, string> NetworkNames(NetworkConfig app)
    {
        var result = new Dictionary<NetworkEntry, string>(ReferenceEqualityComparer.Instance);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in app.Networks.Where(n => n.UseLocalBouncer))
        {
            string baseName = Sanitize(n.Name);
            string name = baseName;
            for (int i = 2; !used.Add(name); i++) name = $"{baseName}-{i}";
            result[n] = name;
        }
        return result;
    }

    /// <summary>Replaces whitespace, '/', '@' and ':' (separators of the bouncer login) with '-'.</summary>
    internal static string Sanitize(string value)
    {
        var chars = value.Trim().Select(c => char.IsWhiteSpace(c) || c is '/' or '@' or ':' ? '-' : c).ToArray();
        return chars.Length > 0 ? new string(chars) : "net";
    }

    private int ListenPort()
    {
        try { return BouncerConfig.Load(ConfigPath).Listen.Port; }
        catch (BouncerConfigException) { return 0; }
    }

    private static bool AcceptsConnections(int port)
    {
        if (port is < 1 or > 65535) return false;
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync(LoopbackAddress, port).Wait(PortProbeTimeout) && tcp.Connected;
        }
        catch (AggregateException) { return false; }
        catch (SocketException) { return false; }
    }

    private int? ReadPid()
    {
        try
        {
            return int.TryParse(File.ReadAllText(PidPath).Trim(), out int pid) && pid > 0 ? pid : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True for a bouncer process name, <c>sexyirc-bounc…</c> (prefix match tolerates the 15-character truncation of
    /// Linux process names).
    /// </summary>
    public static bool IsBouncerProcessName(string name) =>
        name.StartsWith("sexyirc-bounc", StringComparison.Ordinal);

    /// <summary>Whether the bouncer could listen on 127.0.0.1:port (injectable for tests).</summary>
    internal Func<int, bool> IsPortFree { get; init; } = CanBindLoopback;

    /// <summary>Binds 127.0.0.1:port the way the bouncer's listener does, and releases it at once.</summary>
    internal static bool CanBindLoopback(int port)
    {
        if (port is < 1 or > 65535) return false;
        var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
        try
        {
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Name of the live process <c>pid</c>, or null when there is none (injectable for tests).</summary>
    internal Func<int, string?> ProcessNameOf { get; init; } = LiveProcessName;

    /// <summary>Sends a signal to a pid (injectable for tests).</summary>
    internal Action<int, int> Signal { get; init; } = SendSignal;

    private static string? LiveProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited ? null : p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The process exists and is a sexyirc-bouncer (guards against a recycled pid).</summary>
    private bool IsBouncerProcess(int pid) => ProcessNameOf(pid) is { } name && IsBouncerProcessName(name);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal const int SigHup = 1;
    internal const int SigTerm = 15;
    private const int SigKill = 9;

    internal static void SendSignal(int pid, int signal)
    {
        if (!OperatingSystem.IsWindows()) _ = Kill(pid, signal);
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int sig);
}
