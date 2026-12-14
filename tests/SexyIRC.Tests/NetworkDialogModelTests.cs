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

    private static NetworkDialogModel NewNetwork(NetworkConfig config, bool localSupported = true)
    {
        var m = new NetworkDialogModel(config, existing: null, localSupported)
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
        m.Tab = NetworkDialogTab.Direct;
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

    [Theory]
    [InlineData(NetworkDialogTab.RemoteBouncer)]
    [InlineData(NetworkDialogTab.LocalBouncer)]
    public void Proxy_NotValidated_OnBouncerTabs(NetworkDialogTab tab)
    {
        var m = NewNetwork(Config());
        m.Tab = tab;
        m.BouncerHost = "bnc.example";
        m.BouncerUser = "nova/homelab";
        m.BouncerPassword = "pw";
        m.UseProxy = true;
        m.ProxyHost = "";
        Assert.Empty(m.Validate());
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
        var back = new NetworkDialogModel(Config(), e, true);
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
        var m = new NetworkDialogModel(Config(), existing: null, localBouncerSupported: true, extraNames: ["irc.homelab.example"])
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
        var m = new NetworkDialogModel(config, config.Networks[1], localBouncerSupported: true);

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
    public void Validate_RemoteBouncer_NeedsAddressPortUserAndPassword()
    {
        var m = NewNetwork(Config());
        m.Tab = NetworkDialogTab.RemoteBouncer;
        m.Host = "";                                   // the upstream server is the bouncer's business
        m.BouncerHost = "";
        m.BouncerPort = "99999";
        m.BouncerUser = "";
        m.BouncerPassword = "";

        var errors = m.Validate();

        Assert.DoesNotContain(NetworkDialogModel.EmptyHostError, errors);
        Assert.Contains(NetworkDialogModel.EmptyBouncerHostError, errors);
        Assert.Contains(NetworkDialogModel.BouncerPortError, errors);
        Assert.Contains(NetworkDialogModel.BouncerLoginError, errors);

        m.BouncerHost = "pi.example.lan";
        m.BouncerPort = "6697";
        m.BouncerUser = "nova/homelab@laptop";
        m.BouncerPassword = "pw";
        Assert.Empty(m.Validate());
    }

    [Fact]
    public void Validate_EmptyNick_Fails()
    {
        var m = NewNetwork(Config());
        m.Nick = " ";

        Assert.Contains(NetworkDialogModel.NickError, m.Validate());
    }

    [Fact]
    public void Apply_RemoteTab_SetsViaBouncer()
    {
        var m = NewNetwork(Config());
        m.Tab = NetworkDialogTab.RemoteBouncer;
        m.BouncerHost = " pi.example.lan ";
        m.BouncerPort = "7000";
        m.BouncerUser = "nova/homelab@laptop";
        m.BouncerPassword = "pw";
        var entry = new NetworkEntry { UseLocalBouncer = true };

        m.Apply(entry);

        Assert.True(entry.ViaBouncer);
        Assert.False(entry.UseLocalBouncer);
        Assert.Equal("pi.example.lan", entry.BouncerHost);
        Assert.Equal(7000, entry.BouncerPort);
        Assert.Equal("nova/homelab@laptop", entry.BouncerUser);
        Assert.Equal("pw", entry.BouncerPassword);
        Assert.Equal("OFTC", entry.Name);
    }

    [Fact]
    public void Apply_LocalTab_SetsUseLocalBouncer()
    {
        var m = NewNetwork(Config());
        m.Tab = NetworkDialogTab.LocalBouncer;
        m.UseSasl = true;
        m.SaslAccount = "nova";
        m.SaslPassword = "pw";
        m.Autojoin = "#a #b";
        var entry = new NetworkEntry { ViaBouncer = true };

        m.Apply(entry);

        Assert.True(entry.UseLocalBouncer);
        Assert.False(entry.ViaBouncer);
        Assert.Equal("irc.oftc.net", entry.Host);
        Assert.Equal(6697, entry.Port);
        Assert.True(entry.UseSasl);
        Assert.Equal("nova", entry.SaslAccount);
        Assert.Equal("#a #b", entry.Autojoin);
    }

    [Fact]
    public void Apply_DirectTab_ClearsBouncerFlags()
    {
        var m = NewNetwork(Config());
        m.Tab = NetworkDialogTab.Direct;
        m.Port = "6667";
        m.UseTls = false;
        m.AllowInvalidCertificate = true;
        var entry = new NetworkEntry { ViaBouncer = true, UseLocalBouncer = true };

        m.Apply(entry);

        Assert.False(entry.ViaBouncer);
        Assert.False(entry.UseLocalBouncer);
        Assert.Equal(6667, entry.Port);
        Assert.False(entry.UseTls);
        Assert.True(entry.AllowInvalidCertificate);
    }

    [Theory]
    [InlineData(false, false, NetworkDialogTab.Direct)]
    [InlineData(true, false, NetworkDialogTab.RemoteBouncer)]
    [InlineData(false, true, NetworkDialogTab.LocalBouncer)]
    [InlineData(true, true, NetworkDialogTab.LocalBouncer)]
    public void Tab_StartsFromTheEntry(bool viaBouncer, bool useLocalBouncer, NetworkDialogTab expected)
    {
        var config = Config();
        config.LocalBouncer.Enabled = true;
        var entry = config.Networks[0];
        entry.ViaBouncer = viaBouncer;
        entry.UseLocalBouncer = useLocalBouncer;

        Assert.Equal(expected, new NetworkDialogModel(config, entry, localBouncerSupported: true).Tab);
    }

    [Theory]
    [InlineData(true, NetworkDialogTab.RemoteBouncer)]
    [InlineData(false, NetworkDialogTab.Direct)]
    public void Tab_LocalBouncerOff_StartsFromTheEffectiveMode(bool viaBouncer, NetworkDialogTab expected)
    {
        var config = Config();
        config.LocalBouncer.Enabled = false;
        var entry = config.Networks[0];
        entry.UseLocalBouncer = true;                  // stale mark: the session does not use the local bouncer
        entry.ViaBouncer = viaBouncer;

        Assert.Equal(expected, new NetworkDialogModel(config, entry, localBouncerSupported: true).Tab);
    }

    [Fact]
    public void ApplyIdentity_LocalTabWhileOff_ClearsTheStaleMarkOfOtherNetworks()
    {
        var config = Config();
        config.LocalBouncer.Enabled = false;
        config.Networks[1].UseLocalBouncer = true;     // Libera.Chat: stale, connects directly today
        config.Networks[1].ViaBouncer = true;
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: true)
        {
            Tab = NetworkDialogTab.LocalBouncer,
        };

        var edited = m.Apply(config.Networks[0].Clone());
        m.ApplyIdentity(config);

        Assert.True(config.LocalBouncer.Enabled);
        Assert.True(edited.UseLocalBouncer);
        Assert.False(config.Networks[1].UseLocalBouncer);
        Assert.True(config.Networks[1].ViaBouncer);    // still remote, as before
    }

    [Fact]
    public void ApplyIdentity_LocalTabWhileOn_LeavesOtherLocalNetworks()
    {
        var config = Config();
        config.LocalBouncer.Enabled = true;
        config.Networks[1].UseLocalBouncer = true;
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: true)
        {
            Tab = NetworkDialogTab.LocalBouncer,
        };

        m.ApplyIdentity(config);

        Assert.True(config.Networks[1].UseLocalBouncer);
    }

    [Theory]
    [InlineData(NetworkDialogTab.Direct)]
    [InlineData(NetworkDialogTab.RemoteBouncer)]
    public void ApplyIdentity_OtherTabs_LeaveOtherNetworksAndTheSwitch(NetworkDialogTab tab)
    {
        var config = Config();
        config.LocalBouncer.Enabled = true;
        config.Networks[0].UseLocalBouncer = true;
        config.Networks[1].UseLocalBouncer = true;
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: true) { Tab = tab };

        var edited = m.Apply(config.Networks[0].Clone());
        m.ApplyIdentity(config);

        Assert.False(edited.UseLocalBouncer);          // only the edited entry leaves the local bouncer
        Assert.True(config.Networks[1].UseLocalBouncer);
        Assert.True(config.LocalBouncer.Enabled);
    }

    [Fact]
    public void Tab_LocalBouncerNotSupported_FallsBackAndCannotBeChosen()
    {
        var config = Config();
        config.LocalBouncer.Enabled = true;
        config.Networks[0].UseLocalBouncer = true;
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: false);

        Assert.Equal(NetworkDialogTab.Direct, m.Tab);
        m.Tab = NetworkDialogTab.LocalBouncer;
        Assert.Equal(NetworkDialogTab.Direct, m.Tab);
    }

    [Fact]
    public void Apply_DifferentBouncer_ForgetsThePinnedFingerprint()
    {
        var config = Config();
        var entry = config.Networks[0];
        entry.ViaBouncer = true;
        entry.BouncerHost = "pi.example.lan";
        entry.BouncerPort = 6697;
        entry.BouncerUser = "nova/homelab";
        entry.BouncerPassword = "pw";
        entry.BouncerFingerprint = "AA:BB";

        var same = new NetworkDialogModel(config, entry, localBouncerSupported: true);
        Assert.Equal("AA:BB", same.Apply(new NetworkEntry()).BouncerFingerprint);
        Assert.False(same.NeedsFingerprint);

        var moved = new NetworkDialogModel(config, entry, localBouncerSupported: true) { BouncerHost = "PI.casa.lan", BouncerPort = "7000" };
        Assert.Equal("", moved.Apply(new NetworkEntry()).BouncerFingerprint);
        Assert.True(moved.NeedsFingerprint);
    }

    [Fact]
    public void Apply_KeepsTheEntryUnrelatedSettings()
    {
        var config = Config();
        config.Networks[0].AutoConnect = true;
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: true);

        var copy = m.Apply(config.Networks[0].Clone());

        Assert.True(copy.AutoConnect);
        Assert.True(copy.SameSettings(config.Networks[0]));
    }

    [Fact]
    public void ApplyIdentity_WritesNickUserRealName_AndEnablesLocalBouncerForTheLocalTab()
    {
        var config = Config();
        var m = NewNetwork(config);
        m.Nick = " nova2 ";
        m.Username = "";
        m.RealName = "Nova Dos";
        m.Tab = NetworkDialogTab.LocalBouncer;

        m.ApplyIdentity(config);

        Assert.Equal("nova2", config.Nick);
        Assert.Equal("kuser", config.Username);        // empty keeps the old value
        Assert.Equal("Nova Dos", config.RealName);
        Assert.True(config.LocalBouncer.Enabled);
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
        var m = new NetworkDialogModel(config, e, localBouncerSupported: true);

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
        Assert.True(new NetworkDialogModel(Config(), null, true).OffersPresets);
        Assert.False(new NetworkDialogModel(Config(), Config().Networks[0], true).OffersPresets);
    }

    [Fact] public void ApplyPreset_FillsServer_AndNameWhenFree()
    {
        var m = new NetworkDialogModel(Config(), null, true) { Name = "", UseTls = false };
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
        var m = new NetworkDialogModel(Config(), null, true);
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
        var m = new NetworkDialogModel(config, config.Networks[0], localBouncerSupported: true);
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

    [Theory]
    [InlineData(NetworkDialogTab.LocalBouncer)]
    [InlineData(NetworkDialogTab.RemoteBouncer)]
    public void Validate_OwnNicks_IgnoredOnBouncerTabs(NetworkDialogTab tab)
    {
        var m = NewNetwork(Config());
        (m.BouncerHost, m.BouncerPort, m.BouncerUser, m.BouncerPassword) = ("pi.lan", "6697", "nova", "pw");
        m.Tab = tab;
        (m.NetworkNick, m.AltNick) = ("1bad", "bad nick");
        Assert.Empty(m.Validate());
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
        var again = new NetworkDialogModel(config, entry, localBouncerSupported: true);
        Assert.Equal("/msg NickServ IDENTIFY x\n/mode nova +x", again.ConnectCommands);
    }

    [Theory]
    [InlineData(NetworkDialogTab.Direct)]
    [InlineData(NetworkDialogTab.LocalBouncer)]
    [InlineData(NetworkDialogTab.RemoteBouncer)]
    public void ConnectCommands_EachLineMustBeACommand_OnEveryTab(NetworkDialogTab tab)
    {
        var m = NewNetwork(Config());
        (m.BouncerHost, m.BouncerPort, m.BouncerUser, m.BouncerPassword) = ("pi.lan", "6697", "nova", "pw");
        m.Tab = tab;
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

    [Fact]
    public void Validate_Autojoin_IgnoredOnTheRemoteTab()
    {
        var m = NewNetwork(Config());
        (m.BouncerHost, m.BouncerPort, m.BouncerUser, m.BouncerPassword) = ("pi.lan", "6697", "nova", "pw");
        m.Tab = NetworkDialogTab.RemoteBouncer;
        m.Autojoin = "lobby";
        Assert.Empty(m.Validate());
    }

    [Fact]
    public void ForgetFingerprint_ClearsItOnSave_SoItIsConfirmedAgain()
    {
        var config = Config();
        var entry = config.Networks[0];
        (entry.ViaBouncer, entry.BouncerHost, entry.BouncerPort) = (true, "pi.example.lan", 6697);
        (entry.BouncerUser, entry.BouncerPassword, entry.BouncerFingerprint) = ("nova/homelab", "pw", "AA:BB");

        var m = new NetworkDialogModel(config, entry, localBouncerSupported: true);
        Assert.True(m.CanForgetFingerprint);
        Assert.False(m.NeedsFingerprint);

        m.ForgetFingerprint();
        Assert.False(m.CanForgetFingerprint);
        Assert.True(m.NeedsFingerprint);
        Assert.Equal("AA:BB", entry.BouncerFingerprint);                 // untouched until saved
        Assert.Equal("", m.Apply(entry.Clone()).BouncerFingerprint);
    }

    [Fact]
    public void ForgetFingerprint_NothingPinned_CannotForget()
    {
        var m = NewNetwork(Config());
        m.Tab = NetworkDialogTab.RemoteBouncer;
        Assert.False(m.CanForgetFingerprint);
    }
}
