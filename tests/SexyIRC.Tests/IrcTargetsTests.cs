using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcTargetsTests
{
    [Theory]
    [InlineData("NickServ", true)]
    [InlineData("nickserv@services.example", true)]
    [InlineData("*status", true)]
    [InlineData("bob", false)]
    [InlineData("#nickserv", false)]
    public void IsServices(string target, bool expected) => Assert.Equal(expected, IrcTargets.IsServices(target));

    [Fact] public void AnyServices_LooksAtEveryTarget()
    {
        Assert.True(IrcTargets.AnyServices("NickServ,bob"));
        Assert.True(IrcTargets.AnyServices("bob,,ChanServ"));
        Assert.False(IrcTargets.AnyServices("alice,bob,#lobby"));
        Assert.Equal(["a", "b"], IrcTargets.Split("a,,b"));
    }
}
