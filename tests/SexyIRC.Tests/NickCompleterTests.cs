using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class NickCompleterTests
{
    private static readonly string[] Nicks = ["alice", "Alberto", "bob", "dave"];

    [Fact]
    public void AtLineStart_AddsColon()
    {
        var c = new NickCompleter();
        Assert.Equal(("bob: ", 5), c.Complete("bo", 2, Nicks));
    }

    [Fact]
    public void MidLine_AddsSpace_KeepsTextAfterCaret()
    {
        var c = new NickCompleter();
        Assert.Equal(("hola dave !", 10), c.Complete("hola da!", 7, Nicks));
    }

    [Fact]
    public void RepeatedTab_CyclesMatchesCaseInsensitively()
    {
        var c = new NickCompleter();
        var first = c.Complete("al", 2, Nicks)!.Value;
        Assert.Equal("alice: ", first.Text);
        var second = c.Complete(first.Text, first.Caret, Nicks)!.Value;
        Assert.Equal("Alberto: ", second.Text);
        var third = c.Complete(second.Text, second.Caret, Nicks)!.Value;
        Assert.Equal("alice: ", third.Text);
    }

    [Fact]
    public void EditedText_StartsANewCompletion()
    {
        var c = new NickCompleter();
        var first = c.Complete("al", 2, Nicks)!.Value;
        Assert.Equal(("alice: bob ", 11), c.Complete(first.Text + "b", first.Caret + 1, Nicks));
    }

    [Fact]
    public void NoMatchOrEmptyWord_ReturnsNull()
    {
        var c = new NickCompleter();
        Assert.Null(c.Complete("zz", 2, Nicks));
        Assert.Null(c.Complete("hola ", 5, Nicks));
    }
}
