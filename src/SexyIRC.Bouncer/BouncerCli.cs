using System.Text;
using System.Threading.Channels;
using SexyIRC.Core.Bouncer;

namespace SexyIRC.Bouncer;

internal enum CliVerb { Run, HashPassword, Help, Init, Fingerprint }

/// <param name="IsDefaultConfig">No <c>--config</c> was given: <see cref="ConfigPath"/> is the default path.</param>
/// <param name="Init">The flags of <c>init</c> (null for the other commands).</param>
internal sealed record CliCommand(CliVerb Verb, string ConfigPath, bool IsDefaultConfig = false, InitOptions? Init = null);

internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>Requests to re-read the config of a running bouncer (SIGHUP), handled one at a time in order.</summary>
internal sealed class ReloadSignal
{
    private readonly Channel<TaskCompletionSource> _requests = Channel.CreateUnbounded<TaskCompletionSource>();

    /// <summary>Asks for a reload; the task completes once it was handled (applied or rejected).</summary>
    public Task RequestAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests.Writer.TryWrite(done);
        return done.Task;
    }

    internal ValueTask<TaskCompletionSource> NextAsync(CancellationToken ct) => _requests.Reader.ReadAsync(ct);
}

/// <summary>Standard streams for the CLI; <see cref="InputIsTerminal"/> selects the no-echo password prompt.</summary>
internal sealed record CliConsole(TextReader In, TextWriter Out, TextWriter Error, bool InputIsTerminal)
{
    public static CliConsole System => new(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected);
}

/// <summary>
/// <c>sexyirc-bouncer [run] [--config &lt;path&gt;]</c>, <c>init</c>, <c>fingerprint</c> and <c>hash-password</c>.
/// Exit codes: 0 ok, 1 runtime failure, 2 bad usage or bad configuration.
/// </summary>
internal static class BouncerCli
{
    internal const string PidFileName = "bouncer.pid";

    internal const string Usage = """
        Usage:
          sexyirc-bouncer init [options] [--config <path>]   create the config step by step (asks what is missing)
          sexyirc-bouncer [run] [--config <path>]            run the bouncer (SIGHUP reloads the config)
          sexyirc-bouncer fingerprint [--config <path>]      print the SHA-256 fingerprint of the bouncer's certificate
          sexyirc-bouncer hash-password                      read a password from stdin and print its hash for "passwordHash"
          sexyirc-bouncer --help                             show this help

        Default config: ~/.config/sexyirc-bouncer/bouncer.json (certificate, history and state live next to it).

        """ + "\n" + InitOptions.Flags;

    /// <summary>The folder holding the default config folder: <c>~/.config</c>.</summary>
    internal static string DefaultConfigBase => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    private static string DefaultConfigPath(string configBase) => Path.Combine(configBase, "sexyirc-bouncer", "bouncer.json");

    public static CliCommand Parse(string[] args) => Parse(args, DefaultConfigBase);

    /// <param name="configBase">Stands in for <c>~/.config</c> in the default config path (tests).</param>
    internal static CliCommand Parse(string[] args, string configBase)
    {
        string defaultPath = DefaultConfigPath(configBase);
        var verb = CliVerb.Run;
        string? config = null;
        int i = 0;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            verb = args[0] switch
            {
                "run" => CliVerb.Run,
                "hash-password" => CliVerb.HashPassword,
                "help" => CliVerb.Help,
                "init" => CliVerb.Init,
                "fingerprint" => CliVerb.Fingerprint,
                _ => throw new CliUsageException($"Unknown command: {args[0]}"),
            };
            i = 1;
        }

        bool takesConfig = verb is CliVerb.Run or CliVerb.Init or CliVerb.Fingerprint;
        var init = verb == CliVerb.Init ? new InitOptions() : null;
        for (; i < args.Length; i++)
        {
            string a = args[i];
            if (a is "-h" or "--help") return new CliCommand(CliVerb.Help, defaultPath, config is null);
            if (takesConfig && a == "--config")
            {
                if (++i >= args.Length) throw new CliUsageException("--config needs a path.");
                config = args[i];
            }
            else if (takesConfig && a.StartsWith("--config=", StringComparison.Ordinal))
            {
                config = a["--config=".Length..];
            }
            else if (init is null || !InitOptions.TryParse(args, ref i, ref init))
            {
                throw new CliUsageException($"Unexpected argument: {a}");
            }
        }
        if (config is { Length: 0 }) throw new CliUsageException("--config needs a path.");
        return new CliCommand(verb, config ?? defaultPath, config is null, init);
    }

    /// <summary>
    /// Runs the CLI. For <c>run</c>, <paramref name="shutdown"/> (SIGTERM / Ctrl+C) starts the graceful shutdown and
    /// each request on <paramref name="reload"/> (SIGHUP) re-reads the same config file.
    /// </summary>
    public static Task<int> RunAsync(string[] args, CliConsole console, CancellationToken shutdown, ReloadSignal? reload = null) =>
        RunAsync(args, console, shutdown, DefaultConfigBase, reload);

    /// <param name="configBase">Stands in for <c>~/.config</c> in the default config path (tests).</param>
    internal static async Task<int> RunAsync(string[] args, CliConsole console, CancellationToken shutdown, string configBase,
        ReloadSignal? reload = null)
    {
        CliCommand cmd;
        try
        {
            cmd = Parse(args, configBase);
        }
        catch (CliUsageException e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: {e.Message}");
            console.Error.WriteLine(Usage);
            return 2;
        }

        switch (cmd.Verb)
        {
            case CliVerb.Help:
                console.Out.WriteLine(Usage);
                return 0;
            case CliVerb.HashPassword:
                return HashPassword(console);
            case CliVerb.Init:
                return BouncerInit.Init(cmd.ConfigPath, cmd.Init ?? new InitOptions(), console);
            case CliVerb.Fingerprint:
                return BouncerInit.Fingerprint(cmd.ConfigPath, console);
            default:
                return await RunBouncerAsync(cmd.ConfigPath, console, shutdown, reload ?? new ReloadSignal()).ConfigureAwait(false);
        }
    }

    private static int HashPassword(CliConsole console)
    {
        string? password = console.InputIsTerminal ? ReadPasswordFromTerminal(console.Error, "Password: ") : console.In.ReadLine();
        if (string.IsNullOrEmpty(password))
        {
            console.Error.WriteLine("sexyirc-bouncer: password must not be empty.");
            return 1;
        }
        console.Out.WriteLine(PasswordHasher.Hash(password));
        return 0;
    }

    /// <summary>Reads a line from the terminal without echoing it, after writing <paramref name="text"/>.</summary>
    internal static string ReadPasswordFromTerminal(TextWriter prompt, string text)
    {
        prompt.Write(text);
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0) sb.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
            }
        }
        prompt.WriteLine();
        return sb.ToString();
    }

    private static async Task<int> RunBouncerAsync(string configPath, CliConsole console, CancellationToken shutdown,
        ReloadSignal reload)
    {
        string fullPath = Path.GetFullPath(configPath);
        string dir = Path.GetDirectoryName(fullPath)!;
        string pidPath = Path.Combine(dir, PidFileName);
        BouncerConfig config;
        try
        {
            config = BouncerConfig.Load(fullPath);
            BouncerHost.Validate(config);
        }
        catch (BouncerConfigException e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: {e.Message}");
            return 2;
        }

        // Another instance with this config already owns the pid file: leave it (and that instance) alone.
        // Anything else (no such process, our own pid, an unrelated program that reused the pid after a
        // reboot) is a stale file to take over, so a power cut never keeps the bouncer down.
        if (ReadPid(pidPath) is { } other && other != Environment.ProcessId && IsRunningBouncer(other))
        {
            console.Error.WriteLine($"sexyirc-bouncer: already running (pid {other}), pid file {pidPath}");
            return 1;
        }

        try
        {
            BouncerHost host;
            try
            {
                File.WriteAllText(pidPath, Environment.ProcessId + "\n"); // missing or stale: take it over
                host = await BouncerHost.StartAsync(config, dir, console.Out, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // Known (bind, I/O, certificate) or not: report it and exit 1 rather than crash.
                console.Error.WriteLine($"sexyirc-bouncer: cannot start: {e.Message}");
                return 1;
            }

            while (true)
            {
                TaskCompletionSource request;
                try
                {
                    request = await reload.NextAsync(shutdown).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                try
                {
                    await ReloadAsync(host, fullPath, console).ConfigureAwait(false);
                }
                finally
                {
                    request.TrySetResult();
                }
            }

            console.Out.WriteLine("Shutting down");
            await host.DisposeAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: failed: {e.Message}");
            return 1;
        }
        finally
        {
            DeleteOwnPidFile(pidPath); // never leave our pid file behind, whatever happened
        }
    }

    /// <summary>Re-reads <paramref name="configPath"/> and applies it; a bad config is reported and the current one kept.</summary>
    private static async Task ReloadAsync(BouncerHost host, string configPath, CliConsole console)
    {
        console.Out.WriteLine($"Reloading {configPath}");
        try
        {
            var config = BouncerConfig.Load(configPath);
            await host.ReloadAsync(config, CancellationToken.None).ConfigureAwait(false);
        }
        catch (BouncerConfigException e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: reload failed, keeping the current config: {e.Message}");
        }
        catch (Exception e)
        {
            console.Error.WriteLine($"sexyirc-bouncer: reload failed: {e.Message}");
        }
    }

    /// <summary>The pid stored in <paramref name="path"/>; null if the file is missing, unreadable or not a pid.</summary>
    private static int? ReadPid(string path)
    {
        try
        {
            return int.TryParse(File.ReadAllText(path).Trim(), out int pid) && pid > 0 ? pid : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The process exists and is a sexyirc-bouncer. The name check tolerates the 15-character truncation of
    /// Linux process names; it guards against a pid recycled by another program after a reboot.
    /// </summary>
    internal static bool IsBouncerProcessName(string name) =>
        name.StartsWith("sexyirc-bounc", StringComparison.Ordinal);

    private static bool IsRunningBouncer(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && IsBouncerProcessName(p.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // no such process, or it cannot be inspected
        }
    }

    /// <summary>Deletes the pid file only while it still names this process.</summary>
    private static void DeleteOwnPidFile(string path)
    {
        if (ReadPid(path) != Environment.ProcessId) return;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
