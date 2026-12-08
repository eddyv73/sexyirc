using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class ChannelListingTests
{
    static ChannelListing Sample()
    {
        var l = new ChannelListing("homelab", "");
        l.Add(new("#lobby", 3, "bienvenidos"));
        l.Add(new("#dev", 12, "código"));
        l.Add(new("#ops", 12, "lobby de guardia"));
        return l;
    }

    [Fact] public void Sort_ByUsersThenName() =>
        Assert.Equal(["#dev", "#ops", "#lobby"], Sample().View("", ChannelSort.Users).Select(e => e.Name));

    [Fact] public void Sort_ByName() =>
        Assert.Equal(["#dev", "#lobby", "#ops"], Sample().View("", ChannelSort.Name).Select(e => e.Name));

    [Fact] public void Filter_NameOrTopic_IgnoringCase() =>
        Assert.Equal(["#lobby", "#ops"], Sample().View("LOBBY", ChannelSort.Name).Select(e => e.Name));

    [Theory]
    [InlineData("[+nt] tema", "tema")]
    [InlineData("\u00034tema\u0003", "tema")]
    [InlineData("[+nt]", "")]
    [InlineData("[sin modos] tema", "[sin modos] tema")]
    public void CleanTopic(string raw, string clean) => Assert.Equal(clean, ChannelListing.CleanTopic(raw));
}
