using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcModesTests
{
    [Fact]
    public void ParseChannel_PrefixListAndParamModes() =>
        Assert.Equal(
            [new ModeChange(true, 'o', "bob"), new ModeChange(false, 'v', "carol"), new ModeChange(true, 'b', "*!*@x"),
             new ModeChange(true, 'l', "50"), new ModeChange(true, 'n', null)],
            IrcModes.ParseChannel(["+o-v+bln", "bob", "carol", "*!*@x", "50"], new IrcIsupport()));

    [Fact]
    public void ParseChannel_RemovingLimit_TakesNoArgument() =>
        Assert.Equal([new ModeChange(false, 'l', null), new ModeChange(false, 'o', "bob")],
            IrcModes.ParseChannel(["-lo", "bob"], new IrcIsupport()));

    [Fact]
    public void ParseChannel_Malformed_NeverThrows()
    {
        var i = new IrcIsupport();
        Assert.Empty(IrcModes.ParseChannel(["+o"], i));
        Assert.Empty(IrcModes.ParseChannel(["+l"], i));
        Assert.Equal([new ModeChange(true, 'Z', null)], IrcModes.ParseChannel(["+Z", "extra", "args"], i));
        Assert.Empty(IrcModes.ParseChannel([], i));
    }

    [Fact]
    public void ParseUser_SplitsSigns() =>
        Assert.Equal([new ModeChange(true, 'i', null), new ModeChange(false, 'w', null)], IrcModes.ParseUser("+i-w"));
}
