using SexyIRC.App;

namespace SexyIRC.Tests;

public class NetworkEntryStateTests
{
    [Fact]
    public void SameSettings_IgnoresOpenChannels_ButNotNewSettings()
    {
        var a = new NetworkEntry { Name = "n" };
        var b = a.Clone();
        b.OpenChannels = ["#a", "#b"];
        Assert.True(a.SameSettings(b));

        b.AltNick = "nova_";
        Assert.False(a.SameSettings(b));
        b = a.Clone();
        b.ConnectCommands = ["/msg NickServ IDENTIFY x"];
        Assert.False(a.SameSettings(b));
    }

    [Fact]
    public void NewFields_RoundTrip_AndOldConfigsLoadEmpty()
    {
        var e = new NetworkEntry { AltNick = "alt", ConnectCommands = ["/mode me +x"], OpenChannels = ["#c"] };
        var back = System.Text.Json.JsonSerializer.Deserialize<NetworkEntry>(System.Text.Json.JsonSerializer.Serialize(e))!;
        Assert.Equal("alt", back.AltNick);
        Assert.Equal(["/mode me +x"], back.ConnectCommands);
        Assert.Equal(["#c"], back.OpenChannels);

        var old = System.Text.Json.JsonSerializer.Deserialize<NetworkEntry>("{\"Name\":\"x\"}")!;
        Assert.Equal("", old.AltNick);
        Assert.Empty(old.ConnectCommands);
        Assert.Empty(old.OpenChannels);
    }
}
