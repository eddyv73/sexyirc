using SexyIRC.Core.Bouncer;

namespace SexyIRC.Tests;

public class BouncerConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-cfg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private const string SpecJson = """
    {
      "listen": { "address": "0.0.0.0", "port": 6697 },
      "user": "nova",
      "passwordHash": "abc",
      "retentionDays": 30,
      "networks": [
        {
          "name": "homelab",
          "host": "homelab", "port": 6697, "tls": true,
          "allowInvalidCertificate": true,
          "nick": "nova", "user": "nova", "realName": "nova",
          "sasl": { "account": "nova", "password": "pw" },
          "channels": ["#lobby"]
        }
      ]
    }
    """;

    [Fact]
    public void Load_ParsesSpecExample()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "bouncer.json");
        File.WriteAllText(path, SpecJson);

        var cfg = BouncerConfig.Load(path);

        Assert.Equal(6697, cfg.Listen.Port);
        Assert.Equal("nova", cfg.User);
        Assert.Equal(200, cfg.NewClientBacklog);
        var n = Assert.Single(cfg.Networks);
        Assert.Equal("homelab", n.Name);
        Assert.True(n.AllowInvalidCertificate);
        Assert.Equal(["#lobby"], n.Channels);
        Assert.Equal("nova", n.Sasl!.Account);
        Assert.Equal("pw", n.Sasl.Password);
    }

    [Fact]
    public void Load_MissingFile_ThrowsBouncerConfigExceptionWithPath()
    {
        var path = Path.Combine(_dir, "nope.json");
        var ex = Assert.Throws<BouncerConfigException>(() => BouncerConfig.Load(path));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public void Load_InvalidJson_ThrowsBouncerConfigExceptionWithPath()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, "{ not json");
        var ex = Assert.Throws<BouncerConfigException>(() => BouncerConfig.Load(path));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips_AndCreatesDirectory()
    {
        var path = Path.Combine(_dir, "sub", "bouncer.json");
        var cfg = new BouncerConfig { User = "u", PasswordHash = "h" };
        cfg.Networks.Add(new BouncerNetwork { Name = "n", Host = "h", Nick = "k", Channels = ["#a"] });
        cfg.Save(path);

        var back = BouncerConfig.Load(path);
        Assert.Equal("u", back.User);
        Assert.Equal("#a", Assert.Single(back.Networks[0].Channels));
        Assert.Contains("\"passwordHash\"", File.ReadAllText(path));
    }

    [Fact]
    public void Save_SetsMode600_OnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_dir, "bouncer.json");
        new BouncerConfig().Save(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void ToConnectionOptions_MapsFields()
    {
        var n = new BouncerNetwork
        {
            Name = "og", Host = "h", Port = 7000, Tls = false, AllowInvalidCertificate = true,
            Nick = "k", User = "u", RealName = "r", Sasl = new SaslConfig { Account = "a", Password = "p" },
        };
        var o = n.ToConnectionOptions(["#x", "#y"]);
        Assert.Equal("h", o.Host);
        Assert.Equal(7000, o.Port);
        Assert.False(o.UseTls);
        Assert.True(o.AllowInvalidCertificate);
        Assert.Equal("k", o.Nick);
        Assert.Equal("u", o.User);
        Assert.Equal("r", o.RealName);
        Assert.Equal("a", o.SaslAccount);
        Assert.Equal("p", o.SaslPassword);
        Assert.Equal("og", o.DisplayName);
        Assert.Equal(["#x", "#y"], o.AutoJoinChannels);
    }

    private BouncerConfig LoadJson(string json)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "bouncer.json");
        File.WriteAllText(path, json);
        return BouncerConfig.Load(path);
    }

    [Fact]
    public void Load_NullChannels_AreEmpty()
    {
        var cfg = LoadJson("""
            { "user": "nova", "passwordHash": "abc",
              "networks": [ { "name": "n", "host": "h", "nick": "k", "channels": null },
                            { "name": "m", "host": "h", "nick": "k", "channels": ["#a", null, " "] } ] }
            """);

        Assert.Empty(cfg.Networks[0].Channels);
        Assert.Equal(["#a"], cfg.Networks[1].Channels);
    }

    [Fact]
    public void Load_NullNetworksAndListen_UseDefaults()
    {
        var cfg = LoadJson("""{ "user": "nova", "passwordHash": "abc", "networks": null, "listen": null }""");

        Assert.Empty(cfg.Networks);
        Assert.Equal(6697, cfg.Listen.Port);
    }

    [Fact]
    public void Load_NullNetworkEntry_ThrowsBouncerConfigException()
    {
        var ex = Assert.Throws<BouncerConfigException>(() =>
            LoadJson("""{ "user": "nova", "passwordHash": "abc", "networks": [ null ] }"""));
        Assert.Contains("networks", ex.Message);
    }

    [Fact]
    public void SaveAndCertificate_CreateOwnerOnlyDirectories()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode dirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string configDir = Path.Combine(_dir, "a");
        string certDir = Path.Combine(_dir, "b");

        new BouncerConfig().Save(Path.Combine(configDir, "bouncer.json"));
        using var _ = BouncerCertificate.LoadOrCreate(certDir);

        Assert.Equal(dirMode, File.GetUnixFileMode(configDir));
        Assert.Equal(dirMode, File.GetUnixFileMode(certDir));
    }
}
