using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IgnoreMasksTests
{
    [Theory]
    [InlineData("bob", "bob!*@*")]
    [InlineData("*@x.example", "*!*@x.example")]
    [InlineData("b?b!*@*", "b?b!*@*")]
    public void Normalize(string i, string o) => Assert.Equal(o, IgnoreMasks.Normalize(i));

    [Fact]
    public void Wildcards()
    {
        Assert.True(IgnoreMasks.Matches(["*!*@*.example"], "bob!b@h.example", CaseMapping.Rfc1459));
        Assert.True(IgnoreMasks.Matches(["b?b!*@*"], "BOB!b@h", CaseMapping.Rfc1459));
        Assert.False(IgnoreMasks.Matches(["bob!*@*"], "bobby!b@h", CaseMapping.Rfc1459));
    }

    [Fact]
    public void Rfc1459_FoldsBracketsInMasks() =>
        Assert.True(IgnoreMasks.Matches(["nova[]!*@*"], "NOVA{}!u@h", CaseMapping.Rfc1459));

    [Fact]
    public void Ascii_DoesNotFoldBrackets() =>
        Assert.False(IgnoreMasks.Matches(["nova[]!*@*"], "nova{}!u@h", CaseMapping.Ascii));

    [Fact]
    public void NoMask_OrNullPrefix_NoMatch()
    {
        Assert.False(IgnoreMasks.Matches(["bob!*@*"], null, CaseMapping.Rfc1459));
        Assert.False(IgnoreMasks.Matches([], "bob!b@h", CaseMapping.Rfc1459));
    }

    [Fact]
    public void NickOnlyPrefix_HasEmptyUserAndHost()
    {
        Assert.True(IgnoreMasks.Matches(["bob!*@*"], "bob", CaseMapping.Rfc1459));
        Assert.False(IgnoreMasks.Matches(["*!*@h"], "bob", CaseMapping.Rfc1459));
    }
}
