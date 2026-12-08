using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>The SOCKS5 proxy of a direct network: it reaches the connection options, and never a bouncer.</summary>
public class NetworkEntryProxyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-proxy-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static NetworkEntry Proxied() => new()
    {
        Name = "homelab", Host = "homelab.onion", UseProxy = true,
        ProxyHost = "127.0.0.1", ProxyPort = 9050, ProxyUser = "nova", ProxyPassword = "pw",
    };

    [Fact]
    public void Direct_WithProxy_SetsIt() =>
        Assert.Equal(new Socks5Proxy("127.0.0.1", 9050, "nova", "pw"), Proxied().ToConnectionOptions(new NetworkConfig()).Proxy);

    [Fact]
    public void ProxyWithoutUser_HasNoCredentials()
    {
        var e = Proxied();
        e.ProxyUser = "  ";
        var proxy = e.ToConnectionOptions(new NetworkConfig()).Proxy!;
        Assert.Null(proxy.User);
        Assert.Null(proxy.Password);
    }

    [Fact]
    public void UserWithEmptyPassword_HasNoCredentials()
    {
        var e = Proxied();
        e.ProxyPassword = "";
        var proxy = e.ToConnectionOptions(new NetworkConfig()).Proxy!;
        Assert.Null(proxy.User);
        Assert.Null(proxy.Password);
    }

    [Fact]
    public async Task UseProxy_WithABlankHost_RefusesToConnect()
    {
        var h = await SessionHarness.ConnectedAsync();
        var e = Proxied();
        e.Name = h.Session.Entry.Name;
        e.ProxyHost = "  ";
        h.Session.ReplaceEntry(e);
        await h.Session.DisconnectAsync();
        h.Sent.Clear();
        await h.Session.ConnectAsync();
        Assert.Equal(SessionState.Failed, h.Session.State);
        Assert.Equal("proxy socks5: indica el servidor del proxy", h.Session.StateDetail);
        Assert.Contains("proxy socks5: indica el servidor del proxy", h.Texts(h.Session.ServerBuffer));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public void UseProxyOff_OrEmptyHost_IsDirect()
    {
        var off = Proxied();
        off.UseProxy = false;
        Assert.Null(off.ToConnectionOptions(new NetworkConfig()).Proxy);
        var blank = Proxied();
        blank.ProxyHost = "  ";
        Assert.Null(blank.ToConnectionOptions(new NetworkConfig()).Proxy);
    }

    [Fact]
    public void RemoteBouncer_IgnoresTheProxy()
    {
        var e = Proxied();
        e.ViaBouncer = true;
        Assert.Null(e.ToConnectionOptions(new NetworkConfig()).Proxy);
    }

    [Fact]
    public void LocalBouncerEntry_IgnoresTheProxy()
    {
        var cfg = new NetworkConfig { Nick = "nova" };
        var e = Proxied();
        e.UseLocalBouncer = true;
        cfg.Networks.Add(e);
        var mgr = new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer");
        Assert.Null(mgr.EntryFor(e, cfg).ToConnectionOptions(cfg).Proxy);
    }

    [Fact]
    public void LocalBouncerConfig_NeverCarriesTheProxy()
    {
        var cfg = new NetworkConfig { Nick = "nova" };
        var e = Proxied();
        e.UseLocalBouncer = true;       // without this the network is not written to bouncer.json and the test would pass vacuously
        cfg.Networks.Add(e);
        cfg.LocalBouncer.Enabled = true;
        var mgr = new LocalBouncerManager(_dir, "/nonexistent/sexyirc-bouncer");
        mgr.WriteConfig(cfg);
        var written = BouncerConfig.Load(mgr.ConfigPath).Networks;
        Assert.Equal("homelab.onion", Assert.Single(written).Host);
        string json = File.ReadAllText(mgr.ConfigPath);
        Assert.DoesNotContain("9050", json);
        Assert.DoesNotContain("ProxyPassword", json);
        Assert.DoesNotContain("\"pw\"", json);
    }

    [Fact]
    public void BouncerNetwork_HasNoProxySetting()
    {
        Assert.DoesNotContain(typeof(BouncerNetwork).GetProperties(), p => p.Name.Contains("Proxy", StringComparison.OrdinalIgnoreCase));
        Assert.Null(new BouncerNetwork { Name = "homelab", Host = "irc.homelab.example", Nick = "nova" }.ToConnectionOptions([]).Proxy);
    }

    [Fact]
    public async Task Session_Via_SaysSocks5()
    {
        var h = await SessionHarness.ConnectedAsync();
        Assert.Equal("directo", h.Session.Via);
        Assert.False(h.Session.UsesProxy);
        h.Session.ReplaceEntry(Proxied());
        Assert.Equal("directo · socks5", h.Session.Via);
        Assert.True(h.Session.UsesProxy);
    }
}
