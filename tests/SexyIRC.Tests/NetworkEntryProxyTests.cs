using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>The SOCKS5 proxy of a network: it reaches the connection options.</summary>
public class NetworkEntryProxyTests
{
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
