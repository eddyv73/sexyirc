using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SexyIRC.App;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class LocalBouncerManagerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-local-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private string ConfigPath => Path.Combine(_dir, "bouncer.json");

    private LocalBouncerManager Manager() => new(_dir, "/nonexistent/sexyirc-bouncer");

    private static NetworkConfig App() => new()
    {
        Nick = "nova",
        Username = "kuser",
        RealName = "Nova R",
        LocalBouncer = { Enabled = true, Port = 6698, Password = "s3cret-local" },
        Networks =
        {
            new NetworkEntry
            {
                Name = "homelab", Host = "homelab", Port = 6697, UseTls = true,
                UseSasl = true, SaslAccount = "nova", SaslPassword = "upstream-pw",
                Autojoin = "#a, #b", UseLocalBouncer = true,
            },
            new NetworkEntry { Name = "Libera.Chat", Host = "irc.libera.chat", UseLocalBouncer = false },
        },
    };

    [Fact]
    public void WriteConfig_IncludesOnlyMarkedNetworks_ListensOnLoopback()
    {
        Manager().WriteConfig(App());

        var cfg = BouncerConfig.Load(ConfigPath);
        Assert.Equal("127.0.0.1", cfg.Listen.Address);
        Assert.Equal(6698, cfg.Listen.Port);
        Assert.Equal("nova", cfg.User);
        var net = Assert.Single(cfg.Networks);
        Assert.Equal("homelab", net.Name);
        Assert.Equal("homelab", net.Host);
        Assert.Equal(6697, net.Port);
        Assert.True(net.Tls);
        Assert.Equal("nova", net.Nick);
        Assert.Equal("kuser", net.User);
        Assert.Equal("Nova R", net.RealName);
        Assert.Equal("nova", net.Sasl?.Account);
        Assert.Equal("upstream-pw", net.Sasl?.Password);
        Assert.Equal(new[] { "#a", "#b" }, net.Channels);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ConfigPath));
    }

    [Fact]
    public void WriteConfig_PasswordIsHashed_AndVerifies()
    {
        Manager().WriteConfig(App());

        var cfg = BouncerConfig.Load(ConfigPath);
        Assert.DoesNotContain("s3cret-local", File.ReadAllText(ConfigPath));
        Assert.True(PasswordHasher.Verify("s3cret-local", cfg.PasswordHash));
    }

    [Fact]
    public void WriteConfig_GeneratesPasswordOnce()
    {
        var app = App();
        app.LocalBouncer.Password = "";

        Manager().WriteConfig(app);
        string generated = app.LocalBouncer.Password;
        Manager().WriteConfig(app);

        Assert.Equal(32, generated.Length); // 24 bytes base64url, no padding
        Assert.DoesNotContain('+', generated);
        Assert.DoesNotContain('/', generated);
        Assert.Equal(generated, app.LocalBouncer.Password);
        Assert.True(PasswordHasher.Verify(generated, BouncerConfig.Load(ConfigPath).PasswordHash));
    }

    [Fact]
    public void WriteConfig_ReportsChangeOnlyWhenTheConfigDiffers()
    {
        var app = App();
        var m = Manager();

        Assert.True(m.WriteConfig(app));
        Assert.False(m.WriteConfig(app));     // same settings: same file, the hash is reused

        app.Networks[0].Autojoin = "#a #b #c";
        Assert.True(m.WriteConfig(app));

        app.LocalBouncer.Password = "other";
        Assert.True(m.WriteConfig(app));
        Assert.True(PasswordHasher.Verify("other", BouncerConfig.Load(ConfigPath).PasswordHash));
    }

    [Fact]
    public void WriteConfig_SanitizesNetworkAndUserNames()
    {
        var app = App();
        app.Nick = "kar la";
        app.Networks[0].Name = "My Net/1@x:y";

        Manager().WriteConfig(app);

        var cfg = BouncerConfig.Load(ConfigPath);
        Assert.Equal("kar-la", cfg.User);
        Assert.Equal("My-Net-1-x-y", Assert.Single(cfg.Networks).Name);
        Assert.Equal("kar la", cfg.Networks[0].Nick);
    }

    [Fact]
    public void IsRunning_FalseWithoutPidFile()
    {
        Assert.False(Manager().IsRunning());
    }

    [Fact]
    public void IsRunning_FalseWithStalePidFile()
    {
        Directory.CreateDirectory(_dir);
        int deadPid;
        using (var p = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "exit 0"]))!)
        {
            p.WaitForExit();
            deadPid = p.Id;
        }
        File.WriteAllText(Path.Combine(_dir, "bouncer.pid"), deadPid + "\n");

        Assert.False(Manager().IsRunning());
    }

    [Fact]
    public void IsRunning_FalseWhenPidIsAliveButNothingListens()
    {
        Directory.CreateDirectory(_dir);
        var app = App();
        app.LocalBouncer.Port = FreePort();
        var m = Manager();
        m.WriteConfig(app);
        File.WriteAllText(Path.Combine(_dir, "bouncer.pid"), Environment.ProcessId + "\n");

        Assert.False(m.IsRunning());
    }

    [Fact]
    public void EntryFor_UsesLoopbackAndPinnedFingerprint()
    {
        var app = App();
        var m = Manager();
        m.WriteConfig(app);

        var entry = m.EntryFor(app.Networks[0], app);

        string expected;
        using (var cert = BouncerCertificate.LoadOrCreate(_dir))
            expected = CertificatePinning.Fingerprint(cert);
        Assert.True(entry.ViaBouncer);
        Assert.Equal("127.0.0.1", entry.BouncerHost);
        Assert.Equal(6698, entry.BouncerPort);
        Assert.Equal("nova/homelab@sexyirc", entry.BouncerUser);
        Assert.Equal("s3cret-local", entry.BouncerPassword);
        Assert.Equal(expected, entry.BouncerFingerprint);
        Assert.Equal(expected, m.Fingerprint());
        Assert.Equal("homelab", entry.Name);

        var o = entry.ToConnectionOptions(app);
        Assert.Equal("127.0.0.1", o.Host);
        Assert.Equal(6698, o.Port);
        Assert.True(o.UseTls);
        Assert.Equal(expected, o.CertificateFingerprint);
        Assert.Equal("nova/homelab@sexyirc", o.SaslAccount);
    }

    [Fact]
    public void EntryFor_UsesTheSanitizedNames()
    {
        var app = App();
        app.Nick = "kar la";
        app.Networks[0].Name = "My Net";
        var m = Manager();
        m.WriteConfig(app);

        Assert.Equal("kar-la/My-Net@sexyirc", m.EntryFor(app.Networks[0], app).BouncerUser);
    }

    [Theory]
    [InlineData(false, false, LocalBouncerAction.Start)]
    [InlineData(false, true, LocalBouncerAction.Start)]
    [InlineData(true, true, LocalBouncerAction.Reload)]
    [InlineData(true, false, LocalBouncerAction.None)]
    public void Decide_UsesProcessLivenessNotThePort(bool processAlive, bool changed, LocalBouncerAction expected)
    {
        Assert.Equal(expected, LocalBouncerManager.Decide(processAlive, changed));
    }

    [Fact]
    public void Decide_ProcessAlive_ConfigChanged_IsReload()
    {
        Assert.Equal(LocalBouncerAction.Reload, LocalBouncerManager.Decide(processAlive: true, configChanged: true));
    }

    /// <summary>
    /// End to end with the real <c>sexyirc-bouncer</c>: <see cref="LocalBouncerManager.Reload"/> sends SIGHUP, the
    /// same process picks up the added network and the existing one is not dropped.
    /// </summary>
    [Fact]
    public async Task Reload_LiveBouncer_AddsNetworkInTheSameProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var alphaServer = new Support.FakeIrcServer();
        await using var betaServer = new Support.FakeIrcServer();
        var timeout = TimeSpan.FromSeconds(15);
        var m = new LocalBouncerManager(_dir, Path.Combine(AppContext.BaseDirectory, LocalBouncerManager.BinaryName));
        BouncerNetwork Net(string name, int port) =>
            new() { Name = name, Host = "127.0.0.1", Port = port, Tls = false, Nick = "nova" };
        var config = new BouncerConfig
        {
            Listen = new ListenConfig { Address = "127.0.0.1", Port = FreePort() },
            User = "nova",
            PasswordHash = PasswordHasher.Hash("pw"),
            Networks = [Net("alpha", alphaServer.Port)],
        };
        config.Save(ConfigPath);
        try
        {
            m.Start();
            var alpha = await alphaServer.AcceptAsync(timeout);
            await alpha.RegisterAsync();
            Assert.True(await m.WaitUntilRunningAsync(timeout));
            string pid = File.ReadAllText(Path.Combine(_dir, "bouncer.pid")).Trim();

            config.Networks.Add(Net("beta", betaServer.Port));
            config.Save(ConfigPath);
            m.Reload();

            var beta = await betaServer.AcceptAsync(timeout);
            await beta.RegisterAsync();
            Assert.Equal(pid, File.ReadAllText(Path.Combine(_dir, "bouncer.pid")).Trim());
            await alpha.SendAsync("PING :still-there");
            string line;
            do
            {
                line = await alpha.ReadLineAsync(timeout);
                Assert.False(line.StartsWith("QUIT", StringComparison.Ordinal), line); // not dropped
            }
            while (!line.StartsWith("PONG", StringComparison.Ordinal));
        }
        finally
        {
            m.Stop();
        }
    }

    [Theory]
    [InlineData(false, false, LocalBouncerAction.None)]
    [InlineData(false, true, LocalBouncerAction.None)]
    [InlineData(true, false, LocalBouncerAction.None)]
    [InlineData(true, true, LocalBouncerAction.Reload)]
    public void DecideRefresh_ReloadsOnlyALiveBouncerWhoseConfigChanged(bool processAlive, bool changed, LocalBouncerAction expected)
    {
        Assert.Equal(expected, LocalBouncerManager.DecideRefresh(processAlive, changed));
    }

    [Theory]
    [InlineData(true, true, LocalBouncerAction.Stop)]
    [InlineData(true, false, LocalBouncerAction.Stop)]   // a bouncer left running by an earlier rejected reload
    [InlineData(false, true, LocalBouncerAction.None)]
    public void DecideRefresh_NoLocalNetworkLeft_StopsALiveBouncer(bool processAlive, bool changed, LocalBouncerAction expected)
    {
        Assert.Equal(expected, LocalBouncerManager.DecideRefresh(processAlive, changed, hasNetworks: false));
    }

    /// <summary>A manager whose bouncer "runs" as <see cref="RunningPid"/> until it gets SIGTERM; signals are recorded.</summary>
    private LocalBouncerManager FakeRunning(List<(int Pid, int Signal)> signals, Action<int>? onSignal = null)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "bouncer.pid"), RunningPid + "\n");
        bool alive = true;
        return new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer")
        {
            ProcessNameOf = pid => pid == RunningPid && alive ? "sexyirc-bouncer" : null,
            Signal = (pid, sig) =>
            {
                signals.Add((pid, sig));
                if (sig == LocalBouncerManager.SigTerm) alive = false;
                onSignal?.Invoke(sig);
            },
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_LastLocalNetworkGone_StopsTheBouncer_InsteadOfReloading(bool removed)
    {
        var app = App();
        var signals = new List<(int, int)>();
        var m = FakeRunning(signals);
        m.WriteConfig(app);
        if (removed) app.Networks.RemoveAt(0);         // removed in the tree…
        else app.Networks[0].UseLocalBouncer = false;  // …or switched to [directa]

        var result = m.Refresh(app);

        Assert.Equal(LocalBouncerAction.Stop, result.Action);
        Assert.Equal(new[] { (RunningPid, LocalBouncerManager.SigTerm) }, signals);
        Assert.Equal("bouncer local detenido: ya no quedan redes que lo usen", result.Message("/x/bouncer.log"));
    }

    [Fact]
    public void Refresh_ReloadRejected_ReturnsTheBouncersError()
    {
        var app = App();
        string log = Path.Combine(_dir, "bouncer.log");
        var m = FakeRunning([], sig =>
        {
            if (sig == LocalBouncerManager.SigHup)
                File.AppendAllText(log, "Reloading x\nsexyirc-bouncer: reload failed, keeping the current config: Bouncer config: boom\n");
        });
        m.WriteConfig(app);
        File.WriteAllText(log, "sexyirc-bouncer: reload failed, keeping the current config: an older failure\n");
        app.Networks[0].Autojoin = "#c";

        var result = m.Refresh(app);

        Assert.Equal(LocalBouncerAction.Reload, result.Action);
        Assert.Equal("reload failed, keeping the current config: Bouncer config: boom", result.ReloadError);
        Assert.Equal("el bouncer local no aplicó los cambios (reload failed, keeping the current config: Bouncer config: boom); " +
                     "revisa /x/bouncer.log", result.Message("/x/bouncer.log"));
    }

    [Fact]
    public void Refresh_ReloadApplied_HasNothingToReport()
    {
        var app = App();
        string log = Path.Combine(_dir, "bouncer.log");
        var m = FakeRunning([], sig =>
        {
            if (sig == LocalBouncerManager.SigHup)
                File.AppendAllText(log, "Reloading x\n[homelab] restarting\nReloaded: added [], removed [], restarted [homelab], unchanged []\n");
        });
        m.WriteConfig(app);
        app.Networks[0].Autojoin = "#c";

        var result = m.Refresh(app);

        Assert.Equal(new LocalBouncerRefresh(LocalBouncerAction.Reload), result);
        Assert.Null(result.Message("/x/bouncer.log"));
    }

    /// <summary>
    /// End to end with the real <c>sexyirc-bouncer</c>: removing the only local network stops the bouncer, which
    /// QUITs the network, instead of a reload the bouncer would reject (it would stay connected forever).
    /// </summary>
    [Fact]
    public async Task Refresh_LiveBouncer_LastNetworkRemoved_QuitsTheNetwork()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var server = new Support.FakeIrcServer();
        var timeout = TimeSpan.FromSeconds(15);
        var m = new LocalBouncerManager(_dir, Path.Combine(AppContext.BaseDirectory, LocalBouncerManager.BinaryName));
        var app = App();
        app.LocalBouncer.Port = FreePort();
        app.Networks[0] = new NetworkEntry
        {
            Name = "homelab", Host = "127.0.0.1", Port = server.Port, UseTls = false, UseLocalBouncer = true,
        };
        try
        {
            Assert.Equal(LocalBouncerAction.Start, m.EnsureStarted(app));
            var conn = await server.AcceptAsync(timeout);
            await conn.RegisterAsync();
            Assert.True(await m.WaitUntilRunningAsync(timeout));

            app.Networks.RemoveAt(0);
            Assert.Equal(LocalBouncerAction.Stop, m.Refresh(app).Action);

            await conn.ExpectAsync(l => l.StartsWith("QUIT", StringComparison.Ordinal), timeout);
            Assert.False(m.IsProcessAlive());
            Assert.False(File.Exists(Path.Combine(_dir, "bouncer.pid")));
        }
        finally
        {
            m.Stop();
        }
    }

    [Fact]
    public void MoveOffBusyPort_FreePort_IsKept()
    {
        var settings = new LocalBouncerSettings { Port = 6698 };
        var m = new LocalBouncerManager(_dir, "") { IsPortFree = _ => true };

        Assert.Null(m.MoveOffBusyPort(settings));
        Assert.Equal(6698, settings.Port);
    }

    [Fact]
    public void MoveOffBusyPort_TakenByAnotherProgram_UsesTheNextFreeOne()
    {
        var settings = new LocalBouncerSettings { Port = 6698 };
        var m = new LocalBouncerManager(_dir, "") { IsPortFree = p => p != 6698 };

        Assert.Equal("el puerto 6698 estaba ocupado; el bouncer local usa 6699", m.MoveOffBusyPort(settings));
        Assert.Equal(6699, settings.Port);
    }

    [Fact]
    public void MoveOffBusyPort_WholeRangeTaken_Throws()
    {
        var settings = new LocalBouncerSettings { Port = 6698 };
        var m = new LocalBouncerManager(_dir, "") { IsPortFree = _ => false };

        var e = Assert.Throws<LocalBouncerPortsBusyException>(() => m.MoveOffBusyPort(settings));
        Assert.Contains("6698–6710", e.Message);
        Assert.Equal(6698, settings.Port);
    }

    [Fact]
    public void CanBindLoopback_FalseWhileAnotherSocketListens()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            Assert.False(LocalBouncerManager.CanBindLoopback(port));
        }
        finally
        {
            other.Stop();
        }
        Assert.True(LocalBouncerManager.CanBindLoopback(FreePort()));
    }

    [Fact]
    public void EnsureStarted_PortTaken_WritesAndKeepsTheNewPort()
    {
        var app = App();
        var m = new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer") { IsPortFree = p => p != 6698 };

        Assert.Equal(LocalBouncerAction.Start, m.EnsureStarted(app));

        Assert.Equal(6699, app.LocalBouncer.Port);
        Assert.Equal(6699, BouncerConfig.Load(ConfigPath).Listen.Port);
        Assert.Equal("el puerto 6698 estaba ocupado; el bouncer local usa 6699", m.PortNotice);
    }

    [Fact]
    public void EnsureStarted_OwnBouncerRunning_DoesNotProbeThePort()
    {
        var m = FakeRunning([]);
        var probed = new List<int>();
        var probing = new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer")
        {
            ProcessNameOf = pid => pid == RunningPid ? "sexyirc-bouncer" : null,
            Signal = (_, _) => { },
            IsPortFree = p => { probed.Add(p); return false; },
        };

        probing.EnsureStarted(App());

        Assert.Empty(probed);
        Assert.Null(probing.PortNotice);
    }

    [Fact]
    public void Refresh_StoppedBouncer_RewritesTheConfigWithoutStartingIt()
    {
        var app = App();
        var m = Manager();
        m.WriteConfig(app);
        app.Networks.RemoveAt(0);                      // the local network was removed in the dialog

        Assert.Equal(LocalBouncerAction.None, m.Refresh(app).Action);
        Assert.Empty(BouncerConfig.Load(ConfigPath).Networks);
        Assert.False(File.Exists(Path.Combine(_dir, "bouncer.pid")));
    }

    [Fact]
    public void IsProcessAlive_FalseWithStalePidFile()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "bouncer.pid"), Environment.ProcessId + "\n"); // alive, but not a bouncer
        Assert.False(Manager().IsProcessAlive());
    }

    [Fact]
    public void WriteConfig_CarriesAllowInvalidCertificate()
    {
        var app = App();
        app.Networks[0].AllowInvalidCertificate = true;

        Manager().WriteConfig(app);

        Assert.True(Assert.Single(BouncerConfig.Load(ConfigPath).Networks).AllowInvalidCertificate);
    }

    [Fact]
    public void WriteConfig_DefaultsToValidatingTheUpstreamCertificate()
    {
        Manager().WriteConfig(App());

        Assert.False(Assert.Single(BouncerConfig.Load(ConfigPath).Networks).AllowInvalidCertificate);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public void WriteConfig_CreatesOwnerOnlyConfigDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        Manager().WriteConfig(App());

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_dir));
    }

    [Theory]
    [InlineData("sexyirc-bouncer", true)]
    [InlineData("sexyirc-bounce", true)]
    [InlineData("dotnet", false)]
    public void IsBouncerProcessName_AcceptsBouncerNames(string name, bool expected)
    {
        Assert.Equal(expected, LocalBouncerManager.IsBouncerProcessName(name));
        Assert.Equal(expected, SexyIRC.Bouncer.BouncerCli.IsBouncerProcessName(name));
    }

    private const int RunningPid = 424242;

    [Fact]
    public void EnsureStarted_CurrentBouncerRunning_ConfigChanged_IsReloadedNotRestarted()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "bouncer.pid"), RunningPid + "\n");
        var signals = new List<(int, int)>();
        var m = new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer")
        {
            ProcessNameOf = pid => pid == RunningPid ? "sexyirc-bouncer" : null,
            Signal = (pid, sig) => signals.Add((pid, sig)),
        };

        Assert.Equal(LocalBouncerAction.Reload, m.EnsureStarted(App()));
        Assert.Equal(new[] { (RunningPid, LocalBouncerManager.SigHup) }, signals);
    }
}
