using SexyIRC.App.Model;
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

public class CompletionTests
{
    private static readonly CompletionSource Source = new(
        ["carol", "bob", "Alberto", "alice"], ["#lobby", "#dev", "#linux"], ["join", "j", "list", "help", "highlight"]);

    [Fact]
    public void Slash_AtLineStart_CompletesCommands()
    {
        var c = new NickCompleter();
        var first = c.Complete("/h", 2, Source)!.Value;
        Assert.Equal(("/help ", 6), first);
        Assert.Equal("/highlight ", c.Complete(first.Text, first.Caret, Source)!.Value.Text);
        Assert.Equal("/join ", new NickCompleter().Complete("/JO", 3, Source)!.Value.Text);
    }

    [Fact]
    public void Slash_MidLine_IsNotACommand() => Assert.Null(new NickCompleter().Complete("ver /h", 6, Source));

    [Fact]
    public void Hash_CompletesChannels_AnywhereWithASpace()
    {
        var c = new NickCompleter();
        Assert.Equal(("ven a #linux ", 13), c.Complete("ven a #li", 9, Source));
        Assert.Equal(("/join #dev ", 11), new NickCompleter().Complete("/join #d", 8, Source));
        Assert.Equal("#lobby ", new NickCompleter().Complete("#", 1, Source)!.Value.Text);
    }

    [Fact]
    public void Nicks_FollowTheSourceOrder()
    {
        var c = new NickCompleter();
        var first = c.Complete("a", 1, Source)!.Value;
        Assert.Equal("Alberto: ", first.Text);
        Assert.Equal("alice: ", c.Complete(first.Text, first.Caret, Source)!.Value.Text);
    }

    private static BufferLine Said(string nick, int minute, LineKind kind = LineKind.Message, bool self = false) =>
        new(new DateTimeOffset(2026, 1, 1, 12, minute, 0, TimeSpan.Zero), kind, nick, "hola", self, false, false);

    [Fact]
    public void OrderNicks_MostRecentSpeakerFirst_ThenMemberOrder_SelfLast()
    {
        // Members in nick-list order (rank, then name).
        string[] members = ["ana", "nova", "bob", "carol", "dave"];
        var lines = new List<BufferLine>
        {
            Said("carol", 1),
            Said("bob", 2),
            Said("dave", 3, LineKind.Join),            // a join is not speaking
            Said("nova", 4, self: true),
            Said("Carol", 5, LineKind.Action),
            Said("ghost", 6),                          // not a member any more
        };
        Assert.Equal(["carol", "bob", "ana", "dave", "nova"], NickCompleter.OrderNicks(members, lines, "nova"));
    }
}
