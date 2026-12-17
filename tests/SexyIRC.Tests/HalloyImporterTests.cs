using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

/// <summary>Import of Halloy's config.toml. Fixtures only: never the user's real Halloy file (fake hosts and passwords).</summary>
public class HalloyImporterTests : IDisposable
{
    // The real-world shape: a SASL TLS server with the invalid-cert flag and channels, two networks on the same
    // ZNC (no TLS, user "admin/<net>", server password), a commented-out server, and keys SexyIRC does not know.
    private const string Fixture = """
        theme = "ferra"

        [servers.liberachat]
        nickname = "fakenick"
        username = "fakeuser"
        realname = "Fake Person"
        server = "irc.fake-libera.example"
        port = 6697
        channels = ["#fake", "#other"]
        dangerously_accept_invalid_certs = true
        unknown_key = "ignored"

        [servers.liberachat.sasl.plain]
        username = "fakeaccount"
        password = "fake-sasl-pw"

        [servers.znc-one]
        nickname = "fakenick"
        server = "znc.fake.example"
        port = 7000
        use_tls = false
        username = "admin/one"
        password = "fake-znc-pw"

        [servers.znc-two]
        nickname = "fakenick"
        server = "znc.fake.example"
        port = 7000
        use_tls = false
        username = "admin/two"
        password = "fake-znc-pw"

        # [servers.oldnet]
        # nickname = "fakenick"
        # server = "irc.old.example"

        [buffer.channel.topic]
        enabled = true
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"sexyirc-halloy-{Guid.NewGuid():N}");
    private readonly List<(string Context, Exception Error)> _logged = [];
    private int _saves;

    public HalloyImporterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static NetworkConfig Empty() => new() { Nick = "globalnick", Username = "globaluser", RealName = "Global Name" };

    private string WriteFixture(string text = Fixture)
    {
        string path = Path.Combine(_dir, "config.toml");
        File.WriteAllText(path, text);
        return path;
    }

    private SessionManager Sessions(NetworkConfig config) =>
        new(config, o => new IrcClient(o, _ => { }, new ManualTimeProvider()), a => a(), new ManualTimeProvider(), _ => _saves++);

    private void Log(string context, Exception e) => _logged.Add((context, e));

    private static List<string> Lines(Buffer b) => b.Lines.Select(l => l.Text).ToList();

    [Fact]
    public void Import_RealWorldShape_MapsEveryServer()
    {
        var r = HalloyImporter.Import(Fixture, Empty());

        Assert.Equal(["liberachat", "znc-one", "znc-two"], r.Added.Select(n => n.Name));
        Assert.Empty(r.Skipped);

        var libera = r.Added[0];
        Assert.Equal("irc.fake-libera.example", libera.Host);
        Assert.Equal(6697, libera.Port);
        Assert.True(libera.UseTls);
        Assert.True(libera.AllowInvalidCertificate);
        Assert.Equal("#fake #other", libera.Autojoin);
        Assert.True(libera.UseSasl);
        Assert.Equal("fakeaccount", libera.SaslAccount);
        Assert.Equal("fake-sasl-pw", libera.SaslPassword);
        Assert.Equal("fakenick", libera.Nick);
        Assert.Equal("fakeuser", libera.User);
        Assert.Equal("Fake Person", libera.RealName);
        Assert.Equal("", libera.ServerPassword);

        var znc = r.Added[1];
        Assert.Equal("znc.fake.example", znc.Host);
        Assert.Equal(7000, znc.Port);
        Assert.False(znc.UseTls);
        Assert.False(znc.AllowInvalidCertificate);
        Assert.False(znc.UseSasl);
        Assert.Equal("admin/one", znc.User);
        Assert.Equal("fake-znc-pw", znc.ServerPassword);
        Assert.Equal("", znc.RealName);
        Assert.Equal("admin/two", r.Added[2].User);

        Assert.All(r.Added, n =>
        {
            Assert.False(n.AutoConnect);
        });
    }

    [Fact]
    public void Import_Defaults_PortFollowsTlsAndTlsIsOn()
    {
        var r = HalloyImporter.Import("""
            [servers.a]
            server = "irc.a.example"

            [servers.b]
            server = "irc.b.example"
            use_tls = false
            """, Empty());

        Assert.True(r.Added[0].UseTls);
        Assert.Equal(6697, r.Added[0].Port);
        Assert.False(r.Added[0].AllowInvalidCertificate);
        Assert.False(r.Added[1].UseTls);
        Assert.Equal(6667, r.Added[1].Port);
        Assert.Equal("", r.Added[0].Autojoin);
        Assert.Equal("", r.Added[0].Nick);
    }

    [Fact]
    public void Import_SaslExternal_IsIgnoredWithANote()
    {
        var r = HalloyImporter.Import("""
            [servers.certnet]
            server = "irc.cert.example"

            [servers.certnet.sasl.external]
            cert = "/fake/cert.pem"
            """, Empty());

        Assert.False(r.Added.Single().UseSasl);
        Assert.Contains(r.Notes, n => n.Contains("certnet", StringComparison.Ordinal) && n.Contains("SASL external", StringComparison.Ordinal));
    }

    [Fact]
    public void Import_ServerWithoutAddress_IsSkipped()
    {
        var r = HalloyImporter.Import("""
            [servers.broken]
            nickname = "x"
            """, Empty());

        Assert.Empty(r.Added);
        Assert.Equal("broken", r.Skipped.Single().Name);
    }

    [Fact]
    public void Import_NoServers_ImportsNothing()
    {
        var r = HalloyImporter.Import("theme = \"ferra\"\n", Empty());
        Assert.Empty(r.Added);
        Assert.Empty(r.Skipped);
    }

    [Fact]
    public void Import_InvalidToml_Throws()
    {
        Assert.Throws<HalloyImportException>(() => HalloyImporter.Import("[servers.x\nserver = ", Empty()));
    }

    [Fact]
    public void Import_SameNameOrSameHostAndPort_IsSkipped_AndExistingUntouched()
    {
        var existing = Empty();
        var byName = new NetworkEntry { Name = "LiberaChat", Host = "irc.other.example", Port = 6697, Autojoin = "#mine" };
        var byHost = new NetworkEntry { Name = "mi znc", Host = "ZNC.FAKE.EXAMPLE", Port = 7000, User = "admin/one" };
        var byHostTwo = new NetworkEntry { Name = "mi znc 2", Host = "znc.fake.example", Port = 7000, User = "ADMIN/TWO" };
        existing.Networks.Add(byName);
        existing.Networks.Add(byHost);
        existing.Networks.Add(byHostTwo);
        var before = existing.Networks.Select(n => n.Clone()).ToList();

        var r = HalloyImporter.Import(Fixture, existing);

        Assert.Empty(r.Added);
        Assert.Equal(["liberachat", "znc-one", "znc-two"], r.Skipped.Select(s => s.Name));
        Assert.Equal("ya existe", r.Skipped[0].Reason);
        Assert.Equal("mismo servidor que mi znc", r.Skipped[1].Reason);
        Assert.Equal("mismo servidor que mi znc 2", r.Skipped[2].Reason);
        Assert.Equal(3, existing.Networks.Count);
        for (int i = 0; i < before.Count; i++) Assert.True(existing.Networks[i].SameSettings(before[i]));
    }

    [Fact]
    public void Import_SameHostDifferentPort_IsAdded()
    {
        var existing = Empty();
        existing.Networks.Add(new NetworkEntry { Name = "znc tls", Host = "znc.fake.example", Port = 7001 });

        var r = HalloyImporter.Import(Fixture, existing);

        Assert.Equal(3, r.Added.Count);
    }

    [Fact]
    public void ToConnectionOptions_Direct_UsesPerNetworkIdentityAndServerPassword()
    {
        var cfg = Empty();
        var entry = new NetworkEntry
        {
            Name = "znc", Host = "znc.fake.example", Port = 7000, UseTls = false,
            Nick = "netnick", User = "admin/one", RealName = "Net Name", ServerPassword = "fake-pw",
        };

        var o = entry.ToConnectionOptions(cfg);

        Assert.Equal("netnick", o.Nick);
        Assert.Equal("admin/one", o.User);
        Assert.Equal("Net Name", o.RealName);
        Assert.Equal("fake-pw", o.ServerPassword);
    }

    [Fact]
    public void ToConnectionOptions_Direct_EmptyPerNetworkIdentity_UsesGlobal()
    {
        var o = new NetworkEntry { Name = "n", Host = "irc.n.example" }.ToConnectionOptions(Empty());

        Assert.Equal("globalnick", o.Nick);
        Assert.Equal("globaluser", o.User);
        Assert.Equal("Global Name", o.RealName);
        Assert.Null(o.ServerPassword);
    }

    [Fact]
    public void CloneAndSameSettings_IncludeNewFields()
    {
        var a = new NetworkEntry { Nick = "n", User = "u", RealName = "r", ServerPassword = "p" };
        var copy = a.Clone();
        Assert.Equal(("n", "u", "r", "p"), (copy.Nick, copy.User, copy.RealName, copy.ServerPassword));
        Assert.True(copy.SameSettings(a));
        foreach (var change in new Action<NetworkEntry>[] { e => e.Nick = "x", e => e.User = "x", e => e.RealName = "x", e => e.ServerPassword = "x" })
        {
            var other = a.Clone();
            change(other);
            Assert.False(other.SameSettings(a));
        }
    }

    [Fact]
    public void HalloyImported_IsPersisted()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        cfg.HalloyImported = true;
        string path = Path.Combine(_dir, "networks.json");
        cfg.Save(path);

        Assert.True(NetworkConfig.Load(path).HalloyImported);
        Assert.False(new NetworkConfig().HalloyImported);
    }

    [Fact]
    public void AutoImport_RunsOnce_AddsNetworksAndReports()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "liberachat", Host = "irc.fake-libera.example" });
        var sessions = Sessions(cfg);
        string path = WriteFixture();

        var r = HalloyImporter.AutoImport(sessions, cfg, path, _ => _saves++, Log);

        Assert.NotNull(r);
        Assert.True(cfg.HalloyImported);
        Assert.Equal(["liberachat", "znc-one", "znc-two"], cfg.Networks.Select(n => n.Name));
        Assert.Equal(3, sessions.Sessions.Count);
        Assert.True(_saves > 0);
        var lines = Lines(sessions.Sessions[0].ServerBuffer);
        Assert.Contains("Importadas 2 redes de Halloy: znc-one, znc-two", lines);
        Assert.Contains("Omitidas: liberachat (ya existe)", lines);

        // Second start: the flag stops it, even with new servers in Halloy.
        File.AppendAllText(path, "\n[servers.newnet]\nserver = \"irc.new.example\"\n");
        Assert.Null(HalloyImporter.AutoImport(sessions, cfg, path, _ => _saves++, Log));
        Assert.Equal(3, cfg.Networks.Count);
    }

    [Fact]
    public void AutoImport_NoHalloyConfig_DoesNothing()
    {
        var cfg = Empty();
        var sessions = Sessions(cfg);

        Assert.Null(HalloyImporter.AutoImport(sessions, cfg, Path.Combine(_dir, "missing.toml"), _ => _saves++, Log));
        Assert.False(cfg.HalloyImported);
        Assert.Empty(cfg.Networks);
        Assert.Empty(_logged);
    }

    [Fact]
    public void AutoImport_UnparsableConfig_LogsAndDoesNotCrashOrMarkImported()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);

        var r = HalloyImporter.AutoImport(sessions, cfg, WriteFixture("[servers.x\n"), _ => _saves++, Log);

        Assert.Null(r);
        Assert.False(cfg.HalloyImported);
        Assert.Single(cfg.Networks);
        Assert.Single(_logged);
        var line = Assert.Single(Lines(sessions.Sessions[0].ServerBuffer));
        Assert.StartsWith("No se pudo leer la configuración de Halloy: ", line);
        Assert.EndsWith("; usa Ctrl+K → importar redes de Halloy cuando la corrijas.", line);
    }

    [Fact]
    public void ImportCommand_ImportsOnlyNewOnes_AndReportsInTheGivenBuffer()
    {
        var cfg = Empty();
        var sessions = Sessions(cfg);
        string path = WriteFixture();
        HalloyImporter.AutoImport(sessions, cfg, path, _ => _saves++, Log);
        File.AppendAllText(path, "\n[servers.newnet]\nserver = \"irc.new.example\"\n");
        var target = sessions.Sessions[1].ServerBuffer;
        sessions.Active = target;

        HalloyImporter.ImportCommand(sessions, cfg, path, _ => _saves++, Log);

        Assert.Equal(["liberachat", "znc-one", "znc-two", "newnet"], cfg.Networks.Select(n => n.Name));
        Assert.Equal(4, sessions.Sessions.Count);
        var lines = Lines(target);
        Assert.Contains("Importada 1 red de Halloy: newnet", lines);
        Assert.Contains("Omitidas: liberachat (ya existe), znc-one (ya existe), znc-two (ya existe)", lines);
    }

    [Fact]
    public void ImportCommand_NothingNew_SaysSo()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "a", Host = "irc.a.example" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        HalloyImporter.ImportCommand(sessions, cfg, WriteFixture("[servers.a]\nserver = \"irc.a.example\"\n"), _ => _saves++, Log);

        Assert.Contains("No hay redes nuevas en Halloy.", Lines(target));
        Assert.True(cfg.HalloyImported);
    }

    [Fact]
    public void ImportCommand_UnparsableConfig_ShowsTheErrorAndLogs()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        HalloyImporter.ImportCommand(sessions, cfg, WriteFixture("[servers.x\n"), _ => _saves++, Log);

        Assert.Contains(Lines(target), l => l.StartsWith("No se pudo leer la configuración de Halloy", StringComparison.Ordinal)
                                            && !l.Contains("Ctrl+K", StringComparison.Ordinal));
        Assert.Single(_logged);
        Assert.Single(cfg.Networks);
    }

    [Fact]
    public async Task ImportPicked_ImportsThePickedFile()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        var r = await HalloyImporter.ImportPickedAsync(sessions, cfg,
            () => Task.FromResult<Stream?>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Fixture))), _ => _saves++, Log);

        Assert.NotNull(r);
        Assert.Equal(["n", "liberachat", "znc-one", "znc-two"], cfg.Networks.Select(n => n.Name));
        Assert.Contains("Importadas 3 redes de Halloy: liberachat, znc-one, znc-two", Lines(target));
        Assert.True(cfg.HalloyImported);
    }

    [Fact]
    public async Task ImportPicked_Cancelled_DoesNothing()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;
        int before = target.Lines.Count;

        Assert.Null(await HalloyImporter.ImportPickedAsync(sessions, cfg, () => Task.FromResult<Stream?>(null), _ => _saves++, Log));

        Assert.Equal(before, target.Lines.Count);
        Assert.Single(cfg.Networks);
        Assert.False(cfg.HalloyImported);
        Assert.Equal(0, _saves);
    }

    [Fact]
    public async Task ImportPicked_UnreadableFile_ShowsTheErrorAndLogs()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        Assert.Null(await HalloyImporter.ImportPickedAsync(sessions, cfg,
            () => throw new UnauthorizedAccessException("sin permiso"), _ => _saves++, Log));

        Assert.Contains("No se pudo leer la configuración de Halloy: sin permiso", Lines(target));
        Assert.Single(_logged);
        Assert.Single(cfg.Networks);
    }

    [Fact]
    public async Task ImportPicked_UnparsableFile_ShowsTheError()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        await HalloyImporter.ImportPickedAsync(sessions, cfg,
            () => Task.FromResult<Stream?>(new MemoryStream("[servers.x\n"u8.ToArray())), _ => _saves++, Log);

        Assert.Contains(Lines(target), l => l.StartsWith("No se pudo leer la configuración de Halloy", StringComparison.Ordinal));
        Assert.Single(cfg.Networks);
    }

    [Fact]
    public void ImportCommand_MissingConfig_ShowsTheError()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        var target = sessions.Sessions[0].ServerBuffer;
        sessions.Active = target;

        HalloyImporter.ImportCommand(sessions, cfg, Path.Combine(_dir, "missing.toml"), _ => _saves++, Log);

        Assert.Contains(Lines(target), l => l.StartsWith("No se encontró la configuración de Halloy", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultConfigPath_EndsInHalloyConfigToml()
    {
        string p = HalloyImporter.DefaultConfigPath;
        Assert.Equal("config.toml", Path.GetFileName(p));
        Assert.Equal("halloy", Path.GetFileName(Path.GetDirectoryName(p)));
    }
    [Fact]
    public void Import_SameHostAndPort_DifferentUser_IsAdded()
    {
        var existing = Empty();
        existing.Networks.Add(new NetworkEntry { Name = "mi znc", Host = "znc.fake.example", Port = 7000, User = "admin/Other" });

        var r = HalloyImporter.Import(Fixture, existing);

        Assert.Equal(["liberachat", "znc-one", "znc-two"], r.Added.Select(n => n.Name));
    }

    [Fact]
    public void Import_SameHostAndPort_ExistingWithoutOwnUser_ComparesTheGlobalUser()
    {
        var existing = Empty();
        existing.Username = "admin/one";
        existing.Networks.Add(new NetworkEntry { Name = "mi znc", Host = "znc.fake.example", Port = 7000 });

        var r = HalloyImporter.Import(Fixture, existing);

        Assert.Equal(["liberachat", "znc-two"], r.Added.Select(n => n.Name));
        Assert.Equal(new HalloySkipped("znc-one", "mismo servidor que mi znc"), r.Skipped.Single());
    }

    [Fact]
    public void Import_SameHostAndPort_HalloyWithoutUser_IsSkipped()
    {
        var existing = Empty();
        existing.Networks.Add(new NetworkEntry { Name = "libera", Host = "irc.fake-libera.example", Port = 6697, User = "someone" });

        var r = HalloyImporter.Import("[servers.l]\nserver = \"irc.fake-libera.example\"\n", existing);

        Assert.Empty(r.Added);
        Assert.Equal("mismo servidor que libera", r.Skipped.Single().Reason);
    }

    [Fact]
    public void Import_PasswordFromFileOrCommand_AddsANote()
    {
        var r = HalloyImporter.Import("""
            [servers.a]
            server = "irc.a.example"
            password_file = "/fake/pw"

            [servers.b]
            server = "irc.b.example"

            [servers.b.sasl.plain]
            username = "acct"
            password_command = "fake-cmd"

            [servers.c]
            server = "irc.c.example"
            """, Empty());

        Assert.Equal(3, r.Added.Count);
        Assert.Equal(
            ["a: la contraseña viene de un archivo/comando; escríbela a mano.",
             "b: la contraseña viene de un archivo/comando; escríbela a mano."],
            r.Notes);
    }

    [Fact]
    public void Import_BlankName_IsSkipped()
    {
        var r = HalloyImporter.Import("""
            [servers."  "]
            server = "irc.blank.example"
            """, Empty());

        Assert.Empty(r.Added);
        Assert.Equal("sin nombre", r.Skipped.Single().Reason);
    }

    [Fact]
    public void AutoImport_ZeroNetworks_ReportsInTheFirstImportedAndMakesItActive()
    {
        var cfg = Empty();
        var sessions = Sessions(cfg);
        Assert.Null(sessions.Active);

        HalloyImporter.AutoImport(sessions, cfg, WriteFixture(), _ => _saves++, Log);

        Assert.Same(sessions.Sessions[0].ServerBuffer, sessions.Active);
        Assert.Contains("Importadas 3 redes de Halloy: liberachat, znc-one, znc-two", Lines(sessions.Sessions[0].ServerBuffer));
    }

    [Fact]
    public void AutoImport_ReportsInTheActiveBuffer()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "a", Host = "irc.a.example" });
        cfg.Networks.Add(new NetworkEntry { Name = "b", Host = "irc.b.example" });
        var sessions = Sessions(cfg);
        sessions.Active = sessions.Sessions[1].ServerBuffer;

        HalloyImporter.AutoImport(sessions, cfg, WriteFixture(), _ => _saves++, Log);

        Assert.Same(sessions.Sessions[1].ServerBuffer, sessions.Active);
        Assert.Contains(Lines(sessions.Sessions[1].ServerBuffer), l => l.StartsWith("Importadas 3", StringComparison.Ordinal));
    }

    [Fact]
    public void ImportCommand_ZeroNetworks_ImportsAndReports()
    {
        var cfg = Empty();
        cfg.HalloyImported = true;
        var sessions = Sessions(cfg);

        HalloyImporter.ImportCommand(sessions, cfg, WriteFixture(), _ => _saves++, Log);

        Assert.Equal(3, sessions.Sessions.Count);
        Assert.Same(sessions.Sessions[0].ServerBuffer, sessions.Active);
        Assert.Contains("Importadas 3 redes de Halloy: liberachat, znc-one, znc-two", Lines(sessions.Sessions[0].ServerBuffer));
    }

    [Fact]
    public void ImportCommand_SaveFails_SaysItCouldNotSave()
    {
        var cfg = Empty();
        cfg.Networks.Add(new NetworkEntry { Name = "n" });
        var sessions = Sessions(cfg);
        sessions.Active = sessions.Sessions[0].ServerBuffer;

        HalloyImporter.ImportCommand(sessions, cfg, WriteFixture(), _ => throw new IOException("disco lleno"), Log);

        var lines = Lines(sessions.Sessions[0].ServerBuffer);
        Assert.Contains("No se pudo guardar la configuración de SexyIRC: disco lleno", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("No se pudo leer", StringComparison.Ordinal));
        Assert.False(cfg.HalloyImported);
        Assert.Single(_logged);
    }
}
