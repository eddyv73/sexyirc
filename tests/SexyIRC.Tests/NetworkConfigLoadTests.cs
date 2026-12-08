using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>Loading and saving networks.json must never lose the user's networks and passwords. Temp folders only.</summary>
public class NetworkConfigLoadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sexyirc-cfgload-" + Guid.NewGuid().ToString("N"));
    private string NewPath => Path.Combine(_root, "SexyIRC", "networks.json");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static NetworkConfig Mine() => new()
    {
        Nick = "nova",
        Networks =
        {
            new NetworkEntry
            {
                Name = "homelab", Host = "homelab", UseSasl = true, SaslAccount = "nova", SaslPassword = "sasl-pw",
                ViaBouncer = true, BouncerHost = "bnc.example", BouncerPassword = "bnc-pw", BouncerFingerprint = "AB:CD",
            },
        },
    };

    [Fact]
    public void DccFields_RoundTrip_AndOldConfigsLoadDefaults()
    {
        var cfg = new NetworkConfig { Nick = "nova", DccIp = "192.0.2.1", DccIpConfirmed = true };
        cfg.Networks.Add(new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" });
        cfg.Save(NewPath);
        var loaded = NetworkConfig.Load(NewPath);
        Assert.Equal(("192.0.2.1", true), (loaded.DccIp, loaded.DccIpConfirmed));

        File.WriteAllText(NewPath, "{\"Nick\":\"nova\",\"Networks\":[{\"Name\":\"homelab\",\"Host\":\"h.example\"}]}");
        var old = NetworkConfig.Load(NewPath);
        Assert.Equal(("", false), (old.DccIp, old.DccIpConfirmed));
        File.WriteAllText(NewPath, "{\"Nick\":\"nova\",\"DccIp\":null,\"Networks\":[{\"Name\":\"homelab\",\"Host\":\"h.example\"}]}");
        Assert.Equal("", NetworkConfig.Load(NewPath).DccIp);
    }

    [Fact]
    public void ProxyFields_RoundTrip_AndNullsLoadEmpty()
    {
        var cfg = new NetworkConfig { Nick = "nova" };
        cfg.Networks.Add(new NetworkEntry
        {
            Name = "homelab", Host = "homelab.onion", UseProxy = true,
            ProxyHost = "127.0.0.1", ProxyPort = 9050, ProxyUser = "nova", ProxyPassword = "pw",
        });
        cfg.Save(NewPath);
        var e = Assert.Single(NetworkConfig.Load(NewPath).Networks);
        Assert.True(e.UseProxy);
        Assert.Equal(("127.0.0.1", 9050, "nova", "pw"), (e.ProxyHost, e.ProxyPort, e.ProxyUser, e.ProxyPassword));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(NewPath));

        File.WriteAllText(NewPath, "{\"Nick\":\"nova\",\"Networks\":[{\"Name\":\"homelab\",\"Host\":\"h.example\","
            + "\"ProxyHost\":null,\"ProxyUser\":null,\"ProxyPassword\":null}]}");
        var loaded = Assert.Single(NetworkConfig.Load(NewPath).Networks);
        Assert.Equal(("", "", ""), (loaded.ProxyHost, loaded.ProxyUser, loaded.ProxyPassword));
        Assert.False(loaded.UseProxy);
    }

    [Fact]
    public void Load_OldFileWithoutPaneWidths_GetsTheDefaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, "{ \"Nick\": \"nova\", \"Networks\": [] }");

        var cfg = NetworkConfig.Load(NewPath);

        Assert.Equal(260, cfg.TreeWidth);
        Assert.Equal(176, cfg.NicksWidth);
    }

    [Fact]
    public void Load_NoFiles_GivesDefaults_WithoutNotice()
    {
        var cfg = NetworkConfig.Load(NewPath);

        Assert.NotEmpty(cfg.Networks);
        Assert.Null(cfg.LoadNotice);
    }

    [Fact]
    public void Load_CorruptFile_IsMovedAsideAndKept_NotOverwrittenLater()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        const string corrupt = "{ \"Nick\": \"nova\", \"Networks\": [ { \"Name\": \"homelab\", \"SaslPassword\": \"sasl-pw\" ";
        File.WriteAllText(NewPath, corrupt);

        var cfg = NetworkConfig.Load(NewPath);
        cfg.Save(NewPath);                                           // e.g. the first connect saves

        string bad = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(NewPath)!, "networks.json.bad-*"));
        Assert.Equal(corrupt, File.ReadAllText(bad));
        Assert.NotNull(cfg.LoadNotice);
        Assert.Contains(Path.GetFileName(bad), cfg.LoadNotice);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(bad));
    }

    [Fact]
    public void Load_LockedFile_IsNotMovedAside_AndNeverSavedOver()
    {
        Mine().Save(NewPath);
        byte[] before = File.ReadAllBytes(NewPath);

        NetworkConfig cfg;
        // Another process holding it exclusively: an I/O error, not corruption.
        using (new FileStream(NewPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            cfg = NetworkConfig.Load(NewPath);
        cfg.Save(NewPath);                                           // e.g. the first connect saves

        Assert.True(cfg.IsReadOnly);
        Assert.NotEqual("nova", cfg.Nick);                          // the defaults, in memory only
        Assert.NotEmpty(cfg.Networks);
        Assert.NotNull(cfg.LoadNotice);
        Assert.Contains(NewPath, cfg.LoadNotice);
        Assert.Contains("no se guardarán", cfg.LoadNotice);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(NewPath)!, "networks.json.bad-*"));
        Assert.Equal(before, File.ReadAllBytes(NewPath));
    }

    [Fact]
    public void Load_PermissionDenied_IsNotMovedAside_AndNeverSavedOver()
    {
        if (OperatingSystem.IsWindows()) return;
        Mine().Save(NewPath);
        byte[] before = File.ReadAllBytes(NewPath);
        File.SetUnixFileMode(NewPath, UnixFileMode.None);
        try
        {
            try { File.ReadAllText(NewPath); return; } catch (UnauthorizedAccessException) { } // root reads anyway

            var cfg = NetworkConfig.Load(NewPath);
            cfg.Save(NewPath);

            Assert.True(cfg.IsReadOnly);
            Assert.NotNull(cfg.LoadNotice);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(NewPath)!, "networks.json.bad-*"));
        }
        finally
        {
            File.SetUnixFileMode(NewPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal(before, File.ReadAllBytes(NewPath));
    }

    [Fact]
    public void Load_CorruptFile_IsSaveable()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, "not json");

        var cfg = NetworkConfig.Load(NewPath);

        Assert.False(cfg.IsReadOnly);
    }

    [Fact]
    public void Save_IsAtomic_TempFileRenamed_Mode600_NoLeftovers()
    {
        Mine().Save(NewPath);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(NewPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        byte[] oldBytes = File.ReadAllBytes(NewPath);
        // A reader holding the old file: an atomic save (new file renamed over it) leaves its content untouched,
        // an in-place rewrite would truncate it under the reader.
        using var reader = new FileStream(NewPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var cfg = Mine();
        cfg.Nick = "nova2";
        cfg.Save(NewPath);

        Assert.Equal("nova2", NetworkConfig.Load(NewPath).Nick);
        Assert.Equal(new[] { "networks.json" }, Directory.GetFiles(Path.GetDirectoryName(NewPath)!).Select(Path.GetFileName));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(NewPath));
            var seen = new MemoryStream();
            reader.CopyTo(seen);
            Assert.Equal(oldBytes, seen.ToArray());                   // replaced by rename, not rewritten in place
        }
    }

    [Fact]
    public void Save_WhenWriteFails_KeepsTheExistingFile()
    {
        Mine().Save(NewPath);
        byte[] before = File.ReadAllBytes(NewPath);
        var cfg = Mine();
        cfg.Networks[0].Name = new string('x', 10);
        // A read-only folder: the file itself is writable, but no temp file can be created next to it (Unix only).
        if (OperatingSystem.IsWindows()) return;
        string dir = Path.GetDirectoryName(NewPath)!;
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.ThrowsAny<Exception>(() => cfg.Save(NewPath));
        }
        finally
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.Equal(before, File.ReadAllBytes(NewPath));
    }

    [Fact]
    public void LoadNotice_IsShownInTheFirstServerBuffer()
    {
        var cfg = Mine();
        cfg.LoadNotice = "La migración quedó incompleta.";
        var m = new SessionManager(cfg, o => new IrcClient(o, _ => { }, new ManualTimeProvider()), a => a(),
            new ManualTimeProvider(), _ => { });

        Assert.Contains(m.Sessions[0].ServerBuffer.Lines,
            l => l.Kind == LineKind.System && l.Text == "La migración quedó incompleta.");
    }

    [Fact]
    public void OldConfigWithoutIgnores_LoadsEmptyList()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """{"Nick":"nova","Networks":[{"Name":"homelab","Host":"irc.example"}]}""");
        var cfg = NetworkConfig.Load(NewPath);
        Assert.Empty(cfg.Networks[0].Ignores);
        cfg.Networks[0].Ignores.Add("bob!*@*");
        cfg.Save(NewPath);
        Assert.Equal(["bob!*@*"], NetworkConfig.Load(NewPath).Networks[0].Ignores);
    }

    [Fact]
    public void OldConfigWithoutLog_LoadsWithLogOn()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """{"Nick":"nova","Networks":[{"Name":"homelab","Host":"irc.example"}]}""");
        Assert.True(NetworkConfig.Load(NewPath).Log);
    }

    [Fact]
    public void OldConfigWithoutSound_LoadsWithSoundOn()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """{"Nick":"nova","Networks":[{"Name":"homelab","Host":"irc.example"}]}""");
        Assert.True(NetworkConfig.Load(NewPath).Sound);
    }

    [Fact]
    public void OldConfigWithoutMircColors_LoadsWithMircColorsOn()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """{"Nick":"nova","Networks":[{"Name":"homelab","Host":"irc.example"}]}""");
        Assert.True(NetworkConfig.Load(NewPath).MircColors);
    }

    [Fact]
    public void NullListsAndInvalidNotifyNicks_LoadAsEmptyOrDropped()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """
            {"Nick":"nova","Highlights":null,"Networks":[null,
              {"Name":"homelab","Host":"irc.example","Notify":null,"Ignores":null},
              {"Name":"other","Host":"irc.example","Notify":["bob","bob,carol","","#lobby",":x","carol"],"Ignores":["*!*@h"]}]}
            """);
        var cfg = NetworkConfig.Load(NewPath);
        Assert.Empty(cfg.Highlights);
        Assert.Equal(["homelab", "other"], cfg.Networks.Select(n => n.Name));
        Assert.Empty(cfg.Networks[0].Notify);
        Assert.Empty(cfg.Networks[0].Ignores);
        Assert.Equal(["bob", "carol"], cfg.Networks[1].Notify);
        Assert.Equal(["*!*@h"], cfg.Networks[1].Ignores);
    }

    [Fact]
    public void NullOrBlankIgnoresAndHighlights_AreDropped()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """
            {"Nick":"nova","Highlights":["bouncer",null,"","   "],"Networks":[
              {"Name":"homelab","Host":"irc.homelab.example","Ignores":[null,"*!*@h","",  " "]}]}
            """);
        var cfg = NetworkConfig.Load(NewPath);
        Assert.Equal(["bouncer"], cfg.Highlights);
        Assert.Equal(["*!*@h"], cfg.Networks[0].Ignores);
        Assert.False(HighlightWords.Matches(cfg.Highlights, "hola bob"));
    }
}
