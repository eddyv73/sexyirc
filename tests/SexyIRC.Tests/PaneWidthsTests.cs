using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class PaneWidthsTests
{
    [Theory]
    [InlineData(100, 180)] [InlineData(500, 420)] [InlineData(300, 300)] [InlineData(double.NaN, 260)] [InlineData(double.PositiveInfinity, 260)]
    public void Tree(double w, double expected) => Assert.Equal(expected, PaneWidths.Clamp(PaneWidths.Tree, w));

    [Theory]
    [InlineData(50, 120)] [InlineData(400, 320)] [InlineData(200, 200)]
    public void Nicks(double w, double expected) => Assert.Equal(expected, PaneWidths.Clamp(PaneWidths.Nicks, w));

    [Fact]
    public void Buffer_KeepsAtLeast320px()
    {
        // window 900 (MinWidth), nicks 176: the tree reaches 900 - 176 - 320 = 404, not 420
        Assert.Equal(404, PaneWidths.EffectiveMax(PaneWidths.Tree, 900, 176));
        Assert.Equal(404, PaneWidths.Clamp(PaneWidths.Tree, 420, 900, 176));
        Assert.Equal(320, PaneWidths.EffectiveMax(PaneWidths.Nicks, 1200, 260));      // 1200 - 260 - 320 = 620 > 320: the rule's maximum wins
        Assert.Equal(420, PaneWidths.EffectiveMax(PaneWidths.Tree, 1600, 176));       // wide window: the rule's maximum wins
        Assert.Equal(180, PaneWidths.EffectiveMax(PaneWidths.Tree, 500, 176));        // never below Min
    }

    [Fact]
    public void Apply_WindowShrinks_BufferKeeps320()
    {
        var (tree, nicks) = PaneWidths.Apply(900, 420, 320, true);
        Assert.Equal(260, tree);                 // 900 - 320 (full list) - 320 (buffer)
        Assert.Equal(320, nicks);
        Assert.Equal(320, 900 - tree - nicks);
    }

    [Fact]
    public void Apply_ShowingTheNickList_ShrinksTheTreeFirst()
    {
        var hidden = PaneWidths.Apply(900, 420, 176, false);
        Assert.Equal(420, hidden.Tree);          // hidden list counts as 0: 900 - 0 - 320 = 580
        var shown = PaneWidths.Apply(900, 420, 176, true);
        Assert.Equal(404, shown.Tree);
        Assert.Equal(176, shown.Nicks);
        Assert.True(900 - shown.Tree - shown.Nicks >= PaneWidths.MinBuffer);
    }

    [Fact]
    public void Apply_ResetWithTheOtherPaneWide_IsClamped()
    {
        var (tree, nicks) = PaneWidths.Apply(900, PaneWidths.Tree.Default, 320, true);
        Assert.Equal(260, tree);
        Assert.Equal(320, nicks);                // 900 - 260 - 320 = 320
        Assert.True(900 - tree - nicks >= PaneWidths.MinBuffer);
    }

    [Fact]
    public void Apply_NeverBelowMinimums_AndRestoresWhenTheWindowGrows()
    {
        var (tree, nicks) = PaneWidths.Apply(500, 420, 320, true);
        Assert.Equal(180, tree);
        Assert.Equal(120, nicks);
        Assert.Equal((420.0, 320.0), PaneWidths.Apply(1600, 420, 320, true));   // the preference is untouched
    }
}
