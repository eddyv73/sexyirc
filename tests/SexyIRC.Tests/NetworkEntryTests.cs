using SexyIRC.App;

namespace SexyIRC.Tests;

public class NetworkEntryTests
{
    private static NetworkConfig Config() => new()
    {
        Nick = "nova",
        Username = "kuser",
        RealName = "Nova R",
    };

    [Fact]
    public void ToConnectionOptions_Direct_MatchesCurrentBehaviour()
    {
        var n = new NetworkEntry
        {
            Name = "Libera.Chat",
            Host = "irc.libera.chat",
            Port = 6697,
            UseTls = true,
            UseSasl = true,
            SaslAccount = "acct",
            SaslPassword = "pw",
            Autojoin = "#a, #b  #c",
        };

        var o = n.ToConnectionOptions(Config());

        Assert.Equal("irc.libera.chat", o.Host);
        Assert.Equal(6697, o.Port);
        Assert.True(o.UseTls);
        Assert.False(o.AllowInvalidCertificate);
        Assert.Equal("nova", o.Nick);
        Assert.Equal("kuser", o.User);
        Assert.Equal("Nova R", o.RealName);
        Assert.Equal("acct", o.SaslAccount);
        Assert.Equal("pw", o.SaslPassword);
        Assert.Null(o.ServerPassword);
        Assert.Equal(new[] { "#a", "#b", "#c" }, o.AutoJoinChannels);
        Assert.Equal("Libera.Chat", o.DisplayName);
    }

    [Fact]
    public void ToConnectionOptions_Direct_WithoutSasl_HasNoCredentials()
    {
        var n = new NetworkEntry { Host = "irc.oftc.net", UseTls = false, Port = 6667, SaslAccount = "x", SaslPassword = "y" };

        var o = n.ToConnectionOptions(Config());

        Assert.False(o.UseTls);
        Assert.Equal(6667, o.Port);
        Assert.Null(o.SaslAccount);
        Assert.Null(o.SaslPassword);
    }

    [Fact]
    public void Save_CreatesOwnerOnlyFile()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = Path.Combine(Path.GetTempPath(), "sexyirc-netcfg-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "networks.json");
        try
        {
            var cfg = Config();
            cfg.Networks.Add(new NetworkEntry { UseSasl = true, SaslPassword = "secret" });

            cfg.Save(path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            var back = System.Text.Json.JsonSerializer.Deserialize<NetworkConfig>(File.ReadAllText(path))!;
            Assert.Equal("secret", back.Networks[0].SaslPassword);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Save_TightensExistingWorldReadableFile()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = Path.Combine(Path.GetTempPath(), "sexyirc-netcfg-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "networks.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "{}");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                       UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            Config().Save(path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ToConnectionOptions_Direct_CarriesAllowInvalidCertificate()
    {
        var n = new NetworkEntry { Host = "homelab", AllowInvalidCertificate = true };

        Assert.True(n.ToConnectionOptions(Config()).AllowInvalidCertificate);
        Assert.False(new NetworkEntry { Host = "homelab" }.ToConnectionOptions(Config()).AllowInvalidCertificate);
    }
}
