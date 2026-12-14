using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class InputHistoryTests
{
    [Fact]
    public void Up_WalksOlder_Down_BackToTheDraft()
    {
        var h = new InputHistory();
        h.Add("uno");
        h.Add("dos");
        Assert.Equal("dos", h.Older("borrador"));
        Assert.Equal("uno", h.Older("dos"));
        Assert.Null(h.Older("uno"));                   // the oldest: stays
        Assert.Equal("dos", h.Newer());
        Assert.Equal("borrador", h.Newer());           // past the newest: the unsent text
        Assert.False(h.IsWalking);
        Assert.Null(h.Newer());
    }

    [Fact]
    public void Empty_HasNothingToWalk()
    {
        var h = new InputHistory();
        Assert.Null(h.Older("algo"));
        Assert.Null(h.Newer());
    }

    [Fact]
    public void Add_SkipsRepeatsAndBlank_EndsTheWalk_KeepsTheLast100()
    {
        var h = new InputHistory();
        h.Add("a");
        h.Add("a");
        h.Add("  ");
        Assert.Equal(["a"], h.Entries);
        h.Older("");
        h.Add("b");
        Assert.False(h.IsWalking);
        Assert.Equal("b", h.Older(""));

        var full = new InputHistory();
        for (int i = 0; i < 130; i++) full.Add($"l{i}");
        Assert.Equal(InputHistory.Capacity, full.Entries.Count);
        Assert.Equal("l30", full.Entries[0]);
        Assert.Equal("l129", full.Older(""));
    }

    [Fact]
    public void StopWalking_StartsAgainFromTheNewest()
    {
        var h = new InputHistory();
        h.Add("uno");
        h.Add("dos");
        h.Older("");
        h.Older("");
        h.StopWalking();
        Assert.Equal("dos", h.Older("nuevo"));
        Assert.Equal("nuevo", h.Newer());
    }
}
