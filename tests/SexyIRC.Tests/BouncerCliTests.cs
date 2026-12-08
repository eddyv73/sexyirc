using SexyIRC.Bouncer;
using SexyIRC.Bouncer.State;
using SexyIRC.Core.Bouncer;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class BouncerCliTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-cli-" + Guid.NewGuid().ToString("N"));
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private CliConsole Console(string stdin = "") => new(new StringReader(stdin), _out, _err, InputIsTerminal: false);

    // ---- argument parsing --------------------------------------------------

    [Fact]
    public void Parse_NoArguments_IsRunWithDefaultConfig()
    {
        var cmd = BouncerCli.Parse([]);
        Assert.Equal(CliVerb.Run, cmd.Verb);
        Assert.Equal(BouncerConfig.DefaultPath, cmd.ConfigPath);
    }

    [Theory]
    [InlineData("run", "--config", "/x/b.json")]
    [InlineData("--config", "/x/b.json")]
    [InlineData("run", "--config=/x/b.json")]
    public void Parse_Run_WithConfig(params string[] args)
    {
        var cmd = BouncerCli.Parse(args);
        Assert.Equal(CliVerb.Run, cmd.Verb);
        Assert.Equal("/x/b.json", cmd.ConfigPath);
    }

    [Fact]
    public void Parse_HashPassword()
    {
        Assert.Equal(CliVerb.HashPassword, BouncerCli.Parse(["hash-password"]).Verb);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("help")]
    public void Parse_Help(string arg)
    {
        Assert.Equal(CliVerb.Help, BouncerCli.Parse([arg]).Verb);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("run", "--config")]
    [InlineData("run", "--verbose")]
    [InlineData("hash-password", "extra")]
    public void Parse_Invalid_Throws(params string[] args)
    {
        Assert.Throws<CliUsageException>(() => BouncerCli.Parse(args));
    }

    [Fact]
    public async Task Run_InvalidArguments_ExitsWithUsage2()
    {
        int code = await BouncerCli.RunAsync(["bogus"], Console(), CancellationToken.None);
        Assert.Equal(2, code);
        Assert.Contains("Usage", _err.ToString());
    }

    // ---- config errors -------------------------------------------------------

    [Fact]
    public async Task Run_MissingConfig_Exits2_WithClearMessage()
    {
        string path = Path.Combine(_dir, "missing.json");
        int code = await BouncerCli.RunAsync(["run", "--config", path], Console(), CancellationToken.None);
        Assert.Equal(2, code);
        Assert.Contains(path, _err.ToString());
        Assert.Contains("not found", _err.ToString());
    }

    [Fact]
    public async Task Run_MalformedConfig_Exits2()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "bouncer.json");
        File.WriteAllText(path, "{ not json");
        int code = await BouncerCli.RunAsync(["run", "--config", path], Console(), CancellationToken.None);
        Assert.Equal(2, code);
        Assert.Contains("Invalid bouncer config", _err.ToString());
    }

    [Theory]
    [InlineData("user", "must not be empty")]
    [InlineData("passwordHash", "hash-password")]
    [InlineData("networks", "at least one network")]
    [InlineData("listenAddress", "listen.address")]
    [InlineData("duplicateNetwork", "Duplicate network")]
    public async Task Run_SemanticallyInvalidConfig_Exits2(string broken, string expected)
    {
        var config = ValidConfig(port: 6667);
        switch (broken)
        {
            case "user": config.User = ""; break;
            case "passwordHash": config.PasswordHash = ""; break;
            case "networks": config.Networks.Clear(); break;
            case "listenAddress": config.Listen.Address = "not-an-ip"; break;
            case "duplicateNetwork": config.Networks.Add(config.Networks[0]); break;
        }
        string path = Path.Combine(_dir, "bouncer.json");
        config.Save(path);

        int code = await BouncerCli.RunAsync(["run", "--config", path], Console(), CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Contains(expected, _err.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_dir, "bouncer.pid")));
    }

    // ---- hash-password -------------------------------------------------------

    [Fact]
    public async Task HashPassword_FromRedirectedStdin_PrintsVerifiableHash()
    {
        int code = await BouncerCli.RunAsync(["hash-password"], Console("s3cret pass\n"), CancellationToken.None);

        Assert.Equal(0, code);
        string hash = _out.ToString().Trim();
        Assert.True(PasswordHasher.Verify("s3cret pass", hash));
        Assert.DoesNotContain("s3cret", _out.ToString());
    }

    [Fact]
    public async Task HashPassword_EmptyInput_Fails()
    {
        int code = await BouncerCli.RunAsync(["hash-password"], Console(""), CancellationToken.None);
        Assert.Equal(1, code);
        Assert.Equal("", _out.ToString());
        Assert.Contains("empty", _err.ToString());
    }

    // ---- run -----------------------------------------------------------------

    /// <summary>
    /// A real, idle <c>sexyirc-bouncer</c> process (the built apphost waiting on stdin in <c>hash-password</c>),
    /// standing in for another running bouncer instance.
    /// </summary>
    private static System.Diagnostics.Process StartIdleBouncer()
    {
        var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "sexyirc-bouncer"), "hash-password")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        return System.Diagnostics.Process.Start(info)!;
    }

    /// <summary>A long-lived process that is not a bouncer (<c>sleep</c>), as after pid reuse at boot.</summary>
    private static System.Diagnostics.Process StartStranger() =>
        System.Diagnostics.Process.Start(File.Exists("/bin/sleep") ? "/bin/sleep" : "/usr/bin/sleep", "60");

    private static void Kill(System.Diagnostics.Process p)
    {
        try { p.Kill(); p.WaitForExit(5000); }
        catch (InvalidOperationException) { }
        p.Dispose();
    }

    [Fact]
    public async Task Run_WhileAnotherInstanceIsRunning_Exits1_AndLeavesPidFileUntouched()
    {
        if (OperatingSystem.IsWindows()) return; // the bouncer is Linux/macOS only
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(port: 6667).Save(path);
        string pid = Path.Combine(_dir, "bouncer.pid");
        var other = StartIdleBouncer();
        try
        {
            Assert.False(other.HasExited);
            string live = other.Id + "\n";
            File.WriteAllText(pid, live);
            using var guard = new CancellationTokenSource(Timeout); // a wrongly started bouncer would otherwise run forever

            int code = await BouncerCli.RunAsync(["run", "--config", path], Console(), guard.Token);

            Assert.Equal(1, code);
            Assert.Contains($"already running (pid {other.Id})", _err.ToString());
            Assert.Equal(live, File.ReadAllText(pid));
            Assert.False(File.Exists(BouncerCertificate.PfxPath(_dir))); // nothing was started
        }
        finally
        {
            Kill(other);
        }
    }

    [Fact]
    public async Task Run_PidFileWithOwnPid_IsStale_Starts()
    {
        await using var server = new FakeIrcServer();
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(server.Port).Save(path);
        string pid = Path.Combine(_dir, "bouncer.pid");
        File.WriteAllText(pid, Environment.ProcessId + "\n"); // left by an earlier process that got our pid
        using var cts = new CancellationTokenSource();

        var run = BouncerCli.RunAsync(["run", "--config", path], Console(), cts.Token);
        await server.AcceptAsync(Timeout);

        await cts.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(Timeout));
        Assert.False(File.Exists(pid));
    }

    [Fact]
    public async Task Run_PidFileNamingLiveNonBouncerProcess_IsStale_Starts()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var server = new FakeIrcServer();
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(server.Port).Save(path);
        string pid = Path.Combine(_dir, "bouncer.pid");
        var stranger = StartStranger(); // pid reused after a power cut by an unrelated program
        try
        {
            Assert.False(stranger.HasExited);
            File.WriteAllText(pid, stranger.Id + "\n");
            using var cts = new CancellationTokenSource();

            var run = BouncerCli.RunAsync(["run", "--config", path], Console(), cts.Token);
            await server.AcceptAsync(Timeout);
            Assert.Equal(Environment.ProcessId.ToString(), File.ReadAllText(pid).Trim());

            await cts.CancelAsync();
            Assert.Equal(0, await run.WaitAsync(Timeout));
            Assert.False(File.Exists(pid));
        }
        finally
        {
            Kill(stranger);
        }
    }

    [Fact]
    public async Task Run_UnexpectedStartupException_Exits1_AndRemovesPidFile()
    {
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(port: 6667).Save(path);
        var console = new CliConsole(new StringReader(""), new ThrowingWriter(), _err, InputIsTerminal: false);

        int code = await BouncerCli.RunAsync(["run", "--config", path], console, CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Contains("cannot start", _err.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, "bouncer.pid")));
    }

    private sealed class ThrowingWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new InvalidOperationException("stdout is gone");
        public override void Write(string? value) => throw new InvalidOperationException("stdout is gone");
    }

    [Fact]
    public async Task Run_WithStalePidFile_StartsAndReplacesIt()
    {
        await using var server = new FakeIrcServer();
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(server.Port).Save(path);
        string pid = Path.Combine(_dir, "bouncer.pid");
        File.WriteAllText(pid, "2147483646\n"); // no such process
        using var cts = new CancellationTokenSource();

        var run = BouncerCli.RunAsync(["run", "--config", path], Console(), cts.Token);
        await server.AcceptAsync(Timeout);
        Assert.Equal(Environment.ProcessId.ToString(), File.ReadAllText(pid).Trim());

        await cts.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(Timeout));
        Assert.False(File.Exists(pid));
    }

    [Fact]
    public async Task Run_StartupFailure_RemovesOnlyItsOwnPidFile()
    {
        // Occupy a port so the bouncer's bind fails after it wrote its pid file.
        var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            var config = ValidConfig(port: 6667);
            config.Listen.Port = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
            string path = Path.Combine(_dir, "bouncer.json");
            config.Save(path);

            int code = await BouncerCli.RunAsync(["run", "--config", path], Console(), CancellationToken.None);

            Assert.Equal(1, code);
            Assert.Contains("cannot start", _err.ToString());
            Assert.False(File.Exists(Path.Combine(_dir, "bouncer.pid")));
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public async Task Run_PrintsFingerprintAndAddress_WritesPid_AndQuitsUpstreamOnShutdown()
    {
        await using var server = new FakeIrcServer();
        string path = Path.Combine(_dir, "bouncer.json");
        ValidConfig(server.Port).Save(path);
        string pid = Path.Combine(_dir, "bouncer.pid");
        using var cts = new CancellationTokenSource();

        var run = BouncerCli.RunAsync(["run", "--config", path], Console(), cts.Token);
        var upstream = await server.AcceptAsync(Timeout);
        await upstream.RegisterAsync();
        await upstream.ExpectAsync(l => l == "JOIN #lobby", Timeout);
        await upstream.SendAsync(":nova!k@h JOIN #lobby");

        Assert.Equal(Environment.ProcessId.ToString(), File.ReadAllText(pid).Trim());

        await cts.CancelAsync();
        await upstream.ExpectAsync(l => l == "QUIT :sexyirc-bouncer shutting down", Timeout);
        upstream.Drop();
        Assert.Equal(0, await run.WaitAsync(Timeout));

        string output = _out.ToString();
        Assert.Matches(@"Fingerprint: ([0-9A-F]{2}:){31}[0-9A-F]{2}", output);
        Assert.Matches(@"Listening on 127\.0\.0\.1:\d+", output);
        Assert.DoesNotContain("Listening on 127.0.0.1:0", output);

        Assert.False(File.Exists(pid));
        Assert.Contains("#lobby", BouncerState.Load(Path.Combine(_dir, "state.json")).EffectiveChannels("homelab", []));
        Assert.True(Directory.Exists(Path.Combine(_dir, "history")));
        Assert.True(File.Exists(BouncerCertificate.PfxPath(_dir)));
    }

    private static BouncerConfig ValidConfig(int port) => new()
    {
        Listen = new ListenConfig { Address = "127.0.0.1", Port = 0 },
        User = "nova",
        PasswordHash = PasswordHasher.Hash("pw"),
        Networks =
        [
            new BouncerNetwork
            {
                Name = "homelab", Host = "127.0.0.1", Port = port, Tls = false, Nick = "nova",
                Channels = ["#lobby"],
            },
        ],
    };
}
