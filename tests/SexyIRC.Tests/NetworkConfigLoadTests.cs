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
                ServerPassword = "server-pw",
            },
        },
    };

    /// <summary>
    /// Configs written by versions that had a bouncer still carry its settings (per network and the local one): they
    /// load without losing anything else, and such a network now connects straight to its own server.
    /// </summary>
    [Fact]
    public void Load_OldConfigWithBouncerSettings_KeepsEverythingElse_AndConnectsDirectly()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """
            {
              "Nick": "nova", "Username": "luna", "RealName": "Nova R", "Accent": "#FFB547", "Sound": false,
              "LocalBouncer": { "Enabled": true, "Port": 6698, "Password": "local-pw" },
              "Networks": [
                {
                  "Name": "homelab", "Host": "irc.example.net", "Port": 6697, "UseTls": true,
                  "UseSasl": true, "SaslAccount": "nova", "SaslPassword": "sasl-pw", "Autojoin": "#lobby",
                  "ViaBouncer": true, "BouncerHost": "bnc.example.net", "BouncerPort": 7000,
                  "BouncerUser": "nova/homelab@laptop", "BouncerPassword": "bnc-pw", "BouncerFingerprint": "AB:CD",
                  "UseLocalBouncer": false, "AutoConnect": true, "Ignores": ["spam!*@*"]
                },
                { "Name": "other", "Host": "irc.other.example", "UseLocalBouncer": true }
              ]
            }
            """);

        var cfg = NetworkConfig.Load(NewPath);

        Assert.Null(cfg.LoadNotice);
        Assert.False(cfg.IsReadOnly);
        Assert.Equal(("nova", "luna", "Nova R", "#FFB547", false), (cfg.Nick, cfg.Username, cfg.RealName, cfg.Accent, cfg.Sound));
        Assert.Equal(["homelab", "other"], cfg.Networks.Select(n => n.Name));
        var homelab = cfg.Networks[0];
        Assert.True(homelab.AutoConnect);
        Assert.Equal(["spam!*@*"], homelab.Ignores);

        var o = homelab.ToConnectionOptions(cfg);
        Assert.Equal(("irc.example.net", 6697, true), (o.Host, o.Port, o.UseTls));
        Assert.Equal(("nova", "sasl-pw"), (o.SaslAccount, o.SaslPassword));
        Assert.Equal(["#lobby"], o.AutoJoinChannels);

        // Saving drops the old fields.
        cfg.Save(NewPath);
        string saved = File.ReadAllText(NewPath);
        Assert.DoesNotContain("Bouncer", saved);
        Assert.DoesNotContain("bnc-pw", saved);
        Assert.DoesNotContain("local-pw", saved);
    }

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
            {"Nick":"nova","Highlights":["replay",null,"","   "],"Networks":[
              {"Name":"homelab","Host":"irc.homelab.example","Ignores":[null,"*!*@h","",  " "]}]}
            """);
        var cfg = NetworkConfig.Load(NewPath);
        Assert.Equal(["replay"], cfg.Highlights);
        Assert.Equal(["*!*@h"], cfg.Networks[0].Ignores);
        Assert.False(HighlightWords.Matches(cfg.Highlights, "hola bob"));
    }

    [Fact]
    public void AcceptedTerms_RoundTrips_AndOldConfigsAskOnce()
    {
        var cfg = new NetworkConfig { Nick = "nova", AcceptedTerms = true };
        cfg.Networks.Add(new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" });
        cfg.Save(NewPath);
        Assert.True(NetworkConfig.Load(NewPath).AcceptedTerms);

        File.WriteAllText(NewPath, "{\"Nick\":\"nova\",\"Networks\":[{\"Name\":\"homelab\",\"Host\":\"h.example\"}]}");
        Assert.False(NetworkConfig.Load(NewPath).AcceptedTerms);
        Assert.False(NetworkConfig.Defaults().AcceptedTerms);
    }

    [Fact]
    public void Defaults_UseTheMeasuredPresets()
    {
        var nets = NetworkConfig.Defaults().Networks;
        Assert.Equal(["Libera.Chat", "OFTC", "EFNet", "Undernet"], nets.Select(n => n.Name));
        var efnet = nets.Single(n => n.Name == "EFNet");
        Assert.Equal(("irc.efnet.org", 6697, true, true), (efnet.Host, efnet.Port, efnet.UseTls, efnet.AllowInvalidCertificate));
        var undernet = nets.Single(n => n.Name == "Undernet");
        Assert.Equal(("irc.undernet.org", 6667, false, false), (undernet.Host, undernet.Port, undernet.UseTls, undernet.AllowInvalidCertificate));
        var libera = nets.Single(n => n.Name == "Libera.Chat");
        Assert.Equal(("irc.libera.chat", 6697, true, false), (libera.Host, libera.Port, libera.UseTls, libera.AllowInvalidCertificate));
    }

    [Fact]
    public void Load_FixesTheOldBrokenDefaults_AndLeavesEditedEntriesAlone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NewPath)!);
        File.WriteAllText(NewPath, """
            {
              "Nick": "nova",
              "Networks": [
                { "Name": "EFNet", "Host": "irc.efnet.org", "Port": 6697, "UseTls": true, "AllowInvalidCertificate": false, "AutoConnect": true },
                { "Name": "Undernet", "Host": "irc.undernet.org", "Port": 6697, "UseTls": true, "Autojoin": "#ayuda" },
                { "Name": "Mi EFnet", "Host": "irc.efnet.org", "Port": 6697, "UseTls": true },
                { "Name": "Undernet", "Host": "irc.undernet.org", "Port": 7000, "UseTls": true }
              ]
            }
            """);

        var nets = NetworkConfig.Load(NewPath).Networks;

        Assert.Equal(("irc.efnet.org", 6697, true, true, true), (nets[0].Host, nets[0].Port, nets[0].UseTls, nets[0].AllowInvalidCertificate, nets[0].AutoConnect));
        Assert.Equal(("irc.undernet.org", 6667, false, "#ayuda"), (nets[1].Host, nets[1].Port, nets[1].UseTls, nets[1].Autojoin));
        Assert.False(nets[2].AllowInvalidCertificate);                    // another name: the user's own entry
        Assert.Equal((7000, true), (nets[3].Port, nets[3].UseTls));       // another port: edited by the user

        // The fix is in memory and goes out with the next save.
        var cfg = NetworkConfig.Load(NewPath);
        cfg.Save(NewPath);
        Assert.Equal(6667, NetworkConfig.Load(NewPath).Networks[1].Port);
        Assert.Contains("\"Port\": 6667", File.ReadAllText(NewPath));
    }
}
