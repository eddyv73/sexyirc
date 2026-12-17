using SexyIRC.App;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class NetworkDialogModelTests
{
    private static NetworkConfig Config() => new()
    {
        Nick = "nova",
        Username = "kuser",
        RealName = "Nova R",
        Networks =
        {
            new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" },
            new NetworkEntry { Name = "Libera.Chat", Host = "irc.libera.chat" },
        },
    };

    private static NetworkDialogModel NewNetwork(NetworkConfig config)
    {
        var m = new NetworkDialogModel(config, existing: null)
        {
            Name = "OFTC",
            Host = "irc.oftc.net",
            Port = "6697",
        };
        return m;
    }

    [Theory]
    [InlineData("", "1080", "", "", NetworkDialogModel.EmptyProxyHostError)]
    [InlineData("127.0.0.1", "0", "", "", NetworkDialogModel.ProxyPortError)]
    [InlineData("127.0.0.1", "65536", "", "", NetworkDialogModel.ProxyPortError)]
    [InlineData("127.0.0.1", "1080", "", "pw", NetworkDialogModel.ProxyLoginError)]
    [InlineData("127.0.0.1", "1080", "nova", "", NetworkDialogModel.ProxyLoginError)]
    public void Proxy_Validation(string host, string port, string user, string pass, string error)
    {
        var m = NewNetwork(Config());
        m.UseProxy = true;
        (m.ProxyHost, m.ProxyPort, m.ProxyUser, m.ProxyPassword) = (host, port, user, pass);
        Assert.Contains(error, m.Validate());
    }

    [Fact]
    public void Proxy_Valid_HasNoErrors()
    {
        var m = NewNetwork(Config());
        m.UseProxy = true;
        (m.ProxyHost, m.ProxyPort, m.ProxyUser, m.ProxyPassword) = ("127.0.0.1", "9050", "nova", "pw");
        Assert.Empty(m.Validate());
    }

    [Fact]
    public void Proxy_LongLogin_IsRefused()
    {
        var m = NewNetwork(Config());
        m.UseProxy = true;
        (m.ProxyHost, m.ProxyPort, m.ProxyPassword) = ("127.0.0.1", "1080", "pw");
        m.ProxyUser = new string('a', 256);
        Assert.Contains(NetworkDialogModel.ProxyLoginLengthError, m.Validate());
        m.ProxyUser = new string('é', 128);          // 256 bytes in UTF-8
        Assert.Contains(NetworkDialogModel.ProxyLoginLengthError, m.Validate());
        m.ProxyUser = new string('a', 255);
        Assert.DoesNotContain(NetworkDialogModel.ProxyLoginLengthError, m.Validate());
    }

    [Fact]
    public void Apply_WritesProxyFields_AndLoadsThemBack()
    {
        var m = NewNetwork(Config());
        m.UseProxy = true;
        (m.ProxyHost, m.ProxyPort, m.ProxyUser, m.ProxyPassword) = ("  127.0.0.1 ", "9050", " nova ", " pw ");
        var e = m.Apply(new NetworkEntry());
        Assert.True(e.UseProxy);
        Assert.Equal(("127.0.0.1", 9050, "nova", " pw "), (e.ProxyHost, e.ProxyPort, e.ProxyUser, e.ProxyPassword));
        var back = new NetworkDialogModel(Config(), e);
        Assert.Equal((true, "127.0.0.1", "9050", "nova", " pw "), (back.UseProxy, back.ProxyHost, back.ProxyPort, back.ProxyUser, back.ProxyPassword));
    }

    [Fact]
    public void Validate_ValidDirectNetwork_HasNoErrors()
    {
        Assert.Empty(NewNetwork(Config()).Validate());
    }

    [Fact]
    public void Validate_DuplicateName_Fails()
    {
        var m = NewNetwork(Config());
        m.Name = " libera.chat ";

        Assert.Contains(NetworkDialogModel.DuplicateNameError, m.Validate());
    }

    [Fact]
    public void Validate_NameOfALiveSession_Fails()
    {
        var m = new NetworkDialogModel(Config(), existing: null, extraNames: ["irc.homelab.example"])
        {
            Name = " IRC.homelab.example ",
            Host = "irc.homelab.example",
            Port = "6697",
        };

        Assert.Contains(NetworkDialogModel.DuplicateNameError, m.Validate());
    }

    [Fact]
    public void Validate_EmptyName_Fails()
    {
        var m = NewNetwork(Config());
        m.Name = "  ";

        Assert.Contains(NetworkDialogModel.EmptyNameError, m.Validate());
    }

    [Fact]
    public void Validate_EditingKeepsItsOwnName()
    {
        var config = Config();
        var m = new NetworkDialogModel(config, config.Networks[1]);

        Assert.Equal("Libera.Chat", m.Name);
        Assert.Empty(m.Validate());
    }

    [Fact]
    public void Validate_EmptyHost_Fails()
    {
        var m = NewNetwork(Config());
        m.Host = "";

        Assert.Contains(NetworkDialogModel.EmptyHostError, m.Validate());
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("6697", true)]
    [InlineData("65535", true)]
    [InlineData("65536", false)]
    [InlineData("-1", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public void Validate_Port_Range(string port, bool valid)
    {
        var m = NewNetwork(Config());
        m.Port = port;

        Assert.Equal(!valid, m.Validate().Contains(NetworkDialogModel.PortError));
    }

    [Theory]
    [InlineData("", "pw")]
    [InlineData("nova", "")]
    [InlineData(" ", "pw")]
    public void Validate_SaslIncomplete_Fails(string account, string password)
    {
        var m = NewNetwork(Config());
        m.UseSasl = true;
        m.SaslAccount = account;
        m.SaslPassword = password;

        Assert.Contains(NetworkDialogModel.SaslError, m.Validate());
    }

    [Fact]
    public void Validate_SaslOff_IgnoresEmptyAccount()
    {
        var m = NewNetwork(Config());
        m.UseSasl = false;

        Assert.DoesNotContain(NetworkDialogModel.SaslError, m.Validate());
    }

    [Fact]
    public void Validate_EmptyNick_Fails()
    {
        var m = NewNetwork(Config());
        m.Nick = " ";

        Assert.Contains(NetworkDialogModel.NickError, m.Validate());
    }

    [Fact]
    public void Apply_WritesServerFields()
    {
        var m = NewNetwork(Config());
        m.Port = "6667";
        m.UseTls = false;
        m.AllowInvalidCertificate = true;
        m.UseSasl = true;
        m.SaslAccount = "nova";
        m.SaslPassword = "pw";
        m.Autojoin = "#a #b";
        var entry = new NetworkEntry();

        m.Apply(entry);

        Assert.Equal("OFTC", entry.Name);
        Assert.Equal("irc.oftc.net", entry.Host);
        Assert.True(entry.UseSasl);
        Assert.Equal("nova", entry.SaslAccount);
        Assert.Equal("#a #b", entry.Autojoin);
        Assert.Equal(6667, entry.Port);
        Assert.False(entry.UseTls);
        Assert.True(entry.AllowInvalidCertificate);
    }

    [Fact]
    public void Apply_KeepsTheEntryUnrelatedSettings()
    {
        var config = Config();
        config.Networks[0].AutoConnect = true;
        var m = new NetworkDialogModel(config, config.Networks[0]);

        var copy = m.Apply(config.Networks[0].Clone());

        Assert.True(copy.AutoConnect);
        Assert.True(copy.SameSettings(config.Networks[0]));
    }

    [Fact]
    public void ApplyIdentity_WritesNickUserRealName()
    {
        var config = Config();
        var m = NewNetwork(config);
        m.Nick = " nova2 ";
        m.Username = "";
        m.RealName = "Nova Dos";

        m.ApplyIdentity(config);

        Assert.Equal("nova2", config.Nick);
        Assert.Equal("kuser", config.Username);        // empty keeps the old value
        Assert.Equal("Nova Dos", config.RealName);
    }

    [Fact]
    public void PerNetworkIdentityAndServerPassword_LoadAndApply()
    {
        var config = Config();
        var e = config.Networks[0];
        e.Nick = "netnick";
        e.User = "admin/one";
        e.RealName = "Net Name";
        e.ServerPassword = "fake-pw";
        var m = new NetworkDialogModel(config, e);

        Assert.Equal(("netnick", "admin/one", "Net Name", "fake-pw"), (m.NetworkNick, m.NetworkUser, m.NetworkRealName, m.ServerPassword));

        m.NetworkNick = "  other ";
        m.NetworkUser = "";
        m.NetworkRealName = " ";
        m.ServerPassword = "new-pw";
        var copy = m.Apply(e.Clone());

        Assert.Equal(("other", "", "", "new-pw"), (copy.Nick, copy.User, copy.RealName, copy.ServerPassword));
    }

    [Fact]
    public void PerNetworkIdentity_IsOptional_AndLeavesTheGlobalIdentity()
    {
        var config = Config();
        var m = NewNetwork(config);

        Assert.Equal("", m.NetworkNick);
        Assert.Empty(m.Validate());
        m.NetworkNick = "netnick";
        Assert.Empty(m.Validate());
        m.ApplyIdentity(config);

        Assert.Equal("nova", config.Nick);
    }

    [Fact] public void Presets_OnlyWhenAdding()
    {
        Assert.True(new NetworkDialogModel(Config(), null).OffersPresets);
        Assert.False(new NetworkDialogModel(Config(), Config().Networks[0]).OffersPresets);
    }

    [Fact] public void ApplyPreset_FillsServer_AndNameWhenFree()
    {
        var m = new NetworkDialogModel(Config(), null) { Name = "", UseTls = false };
        m.ApplyPreset(NetworkPresets.All.Single(p => p.Name == "OFTC"));
        Assert.Equal(("OFTC", "irc.oftc.net", "6697", true), (m.Name, m.Host, m.Port, m.UseTls));
        m.ApplyPreset(NetworkPresets.All.Single(p => p.Name == "QuakeNet"));
        Assert.Equal(("QuakeNet", "6667", false), (m.Name, m.Port, m.UseTls));
        m.Name = "homelab-2";
        m.ApplyPreset(NetworkPresets.All[0]);
        Assert.Equal("homelab-2", m.Name);
    }

    [Fact] public void ApplyPreset_AlwaysSetsTheCertificateFlag()
    {
        var m = new NetworkDialogModel(Config(), null);
        m.ApplyPreset(NetworkPresets.All.Single(p => p.Name == "EFnet"));
        Assert.True(m.AllowInvalidCertificate);
        m.ApplyPreset(NetworkPresets.All.Single(p => p.Name == "Libera.Chat"));
        Assert.False(m.AllowInvalidCertificate);
    }

    [Fact]
    public void AltNick_LoadsAppliesAndTrims()
    {
        var config = Config();
        config.Networks[0].AltNick = "nova_";
        var m = new NetworkDialogModel(config, config.Networks[0]);
        Assert.Equal("nova_", m.AltNick);

        m.AltNick = "  nova__ ";
        Assert.Equal("nova__", m.Apply(new NetworkEntry()).AltNick);
        m.AltNick = "";
        Assert.Equal("", m.Apply(new NetworkEntry()).AltNick);
    }

    [Theory]
    [InlineData("", "nova", "nova_")]
    [InlineData("nova_oftc", "nova", "nova_oftc_")]
    [InlineData(" ", "", "")]
    public void AltNickPlaceholder_IsTheEffectiveNickAndUnderscore(string own, string shared, string expected)
    {
        var m = NewNetwork(Config());
        (m.NetworkNick, m.Nick) = (own, shared);
        Assert.Equal(expected, m.AltNickPlaceholder);
    }

    [Theory]
    [InlineData("nova", "", "", null)]
    [InlineData("nova", "", "nova_", null)]
    [InlineData("no va", "", "", "nick: sin espacios")]
    [InlineData("nova", "1nova", "", "nick de esta red: no puede empezar por un número ni por -")]
    [InlineData("nova", "", "nóva", "nick alterno: el carácter «ó» no se permite")]
    [InlineData("nova", "", "NOVA", NetworkDialogModel.AltNickSameError)]
    [InlineData("nova", "oftc", "oftc", NetworkDialogModel.AltNickSameError)]
    public void Validate_Nicks_UseIrcNickRules(string nick, string own, string alt, string? error)
    {
        var m = NewNetwork(Config());
        (m.Nick, m.NetworkNick, m.AltNick) = (nick, own, alt);
        var errors = m.Validate();
        if (error is null) Assert.Empty(errors);
        else Assert.Contains(errors, e => e.StartsWith(error, StringComparison.Ordinal));
    }

    [Fact]
    public void ConnectCommands_TrimmedWithoutEmptyLines_AndLoadedBack()
    {
        var config = Config();
        var m = NewNetwork(config);
        m.ConnectCommands = "  /msg NickServ IDENTIFY x \r\n\n   \n/mode nova +x\n";
        Assert.Empty(m.Validate());

        var entry = m.Apply(new NetworkEntry());
        Assert.Equal(["/msg NickServ IDENTIFY x", "/mode nova +x"], entry.ConnectCommands);

        config.Networks.Add(entry);
        var again = new NetworkDialogModel(config, entry);
        Assert.Equal("/msg NickServ IDENTIFY x\n/mode nova +x", again.ConnectCommands);
    }

    [Fact]
    public void ConnectCommands_EachLineMustBeACommand()
    {
        var m = NewNetwork(Config());
        m.ConnectCommands = "/join #a\n\nmsg NickServ hola";
        Assert.Contains(NetworkDialogModel.ConnectCommandError(2), m.Validate());
    }

    [Theory]
    [InlineData("#lobby #priv:clave", true)]
    [InlineData("#a,&local +modeless !safe", true)]
    [InlineData("", true)]
    [InlineData("#lobby priv", false)]
    public void Validate_Autojoin_ItemsAreChannels(string autojoin, bool valid)
    {
        var m = NewNetwork(Config());
        m.Autojoin = autojoin;
        var errors = m.Validate();
        if (valid) Assert.Empty(errors);
        else Assert.Equal([NetworkDialogModel.AutojoinError("priv")], errors);
    }
}
