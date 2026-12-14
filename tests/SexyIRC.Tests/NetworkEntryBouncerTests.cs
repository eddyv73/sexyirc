using SexyIRC.App;

namespace SexyIRC.Tests;

public class NetworkEntryBouncerTests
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
        Assert.Null(o.CertificateFingerprint);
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
    public void ToConnectionOptions_ViaBouncer_UsesBouncerEndpointSaslAndFingerprint()
    {
        var n = new NetworkEntry
        {
            Name = "homelab",
            Host = "homelab",
            Port = 6697,
            UseTls = false,
            UseSasl = true,
            SaslAccount = "upstream-acct",
            SaslPassword = "upstream-pw",
            ViaBouncer = true,
            BouncerHost = "bnc.example.org",
            BouncerPort = 7000,
            BouncerUser = "nova/homelab@laptop",
            BouncerPassword = "bncpw",
            BouncerFingerprint = "AB:CD:EF",
        };

        var o = n.ToConnectionOptions(Config());

        Assert.Equal("bnc.example.org", o.Host);
        Assert.Equal(7000, o.Port);
        Assert.True(o.UseTls);
        Assert.Equal("nova/homelab@laptop", o.SaslAccount);
        Assert.Equal("bncpw", o.SaslPassword);
        Assert.Equal("AB:CD:EF", o.CertificateFingerprint);
        Assert.Equal("nova", o.Nick);
        Assert.Equal("homelab", o.DisplayName);
    }

    [Fact]
    public void ToConnectionOptions_ViaBouncer_NoAutojoin()
    {
        var n = new NetworkEntry
        {
            Autojoin = "#a #b",
            ViaBouncer = true,
            BouncerHost = "bnc.example.org",
            BouncerUser = "nova/homelab",
            BouncerPassword = "bncpw",
        };

        var o = n.ToConnectionOptions(Config());

        Assert.Empty(o.AutoJoinChannels);
    }

    [Fact]
    public void ToConnectionOptions_ViaBouncer_EmptyFingerprint_IsNull()
    {
        var n = new NetworkEntry { ViaBouncer = true, BouncerHost = "bnc", BouncerUser = "u/n", BouncerPassword = "p" };

        Assert.Null(n.ToConnectionOptions(Config()).CertificateFingerprint);
    }

    [Fact]
    public void BouncerFields_RoundTripThroughJson()
    {
        var cfg = Config();
        cfg.Networks.Add(new NetworkEntry
        {
            ViaBouncer = true,
            BouncerHost = "bnc",
            BouncerPort = 7000,
            BouncerUser = "nova/homelab@laptop",
            BouncerPassword = "p",
            BouncerFingerprint = "AB:CD",
            UseLocalBouncer = true,
        });

        string json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var back = System.Text.Json.JsonSerializer.Deserialize<NetworkConfig>(json)!.Networks[0];

        Assert.True(back.ViaBouncer);
        Assert.Equal("bnc", back.BouncerHost);
        Assert.Equal(7000, back.BouncerPort);
        Assert.Equal("nova/homelab@laptop", back.BouncerUser);
        Assert.Equal("p", back.BouncerPassword);
        Assert.Equal("AB:CD", back.BouncerFingerprint);
        Assert.True(back.UseLocalBouncer);
    }

    [Fact]
    public void NewEntry_BouncerDefaults()
    {
        var n = new NetworkEntry();
        Assert.False(n.ViaBouncer);
        Assert.Equal("", n.BouncerHost);
        Assert.Equal(6697, n.BouncerPort);
        Assert.Equal("", n.BouncerUser);
        Assert.Equal("", n.BouncerPassword);
        Assert.Equal("", n.BouncerFingerprint);
        Assert.False(n.UseLocalBouncer);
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
            cfg.Networks.Add(new NetworkEntry { ViaBouncer = true, BouncerPassword = "secret" });

            cfg.Save(path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            var back = System.Text.Json.JsonSerializer.Deserialize<NetworkConfig>(File.ReadAllText(path))!;
            Assert.Equal("secret", back.Networks[0].BouncerPassword);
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

    [Fact]
    public void ToConnectionOptions_ViaBouncer_IgnoresAllowInvalidCertificate()
    {
        var n = new NetworkEntry
        {
            ViaBouncer = true, BouncerHost = "bnc.example", BouncerFingerprint = "AB:CD",
            AllowInvalidCertificate = true,
        };

        var o = n.ToConnectionOptions(Config());

        Assert.False(o.AllowInvalidCertificate);
        Assert.Equal("AB:CD", o.CertificateFingerprint);
    }
}
