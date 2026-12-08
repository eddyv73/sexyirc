using SexyIRC.App;

namespace SexyIRC.Tests;

public class NetworkPresetsTests
{
    [Fact] public void TheTenNetworks_InOrder() =>
        Assert.Equal(["Libera.Chat", "OFTC", "EFnet", "IRCnet", "Rizon", "QuakeNet", "Undernet", "DALnet", "hackint", "tilde.chat"],
            NetworkPresets.All.Select(p => p.Name));

    [Fact] public void PortsTlsAndCertificate()
    {
        Assert.All(NetworkPresets.All.Where(p => p.Tls), p => Assert.Equal(6697, p.Port));
        Assert.Equal(new NetworkPreset("QuakeNet", "irc.quakenet.org", 6667, false), NetworkPresets.All.Single(p => p.Name == "QuakeNet"));
        Assert.Equal(new NetworkPreset("Undernet", "irc.undernet.org", 6667, false), NetworkPresets.All.Single(p => p.Name == "Undernet"));
        Assert.Equal(new NetworkPreset("EFnet", "irc.efnet.org", 6697, true, AllowInvalidCertificate: true), NetworkPresets.All.Single(p => p.Name == "EFnet"));
        Assert.Equal(["EFnet"], NetworkPresets.All.Where(p => p.AllowInvalidCertificate).Select(p => p.Name));
    }
}
