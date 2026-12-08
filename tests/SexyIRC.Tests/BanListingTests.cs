using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class BanListingTests
{
    [Fact] public void Loading_UntilEveryListEnds()
    {
        var l = new BanListing("#lobby", "be");
        l.Add(new('b', "*!*@x", "alice", null));
        l.End('b');
        Assert.True(l.Loading);
        l.End('e');
        Assert.False(l.Loading);
    }

    [Fact] public void Add_NoDuplicates_RemoveByModeAndMask()
    {
        var l = new BanListing("#lobby", "b");
        l.Add(new('b', "*!*@X", "alice", null));
        l.Add(new('b', "*!*@x", "bob", null));
        Assert.Single(l.Entries);
        l.Remove('e', "*!*@x");
        Assert.Single(l.Entries);
        l.Remove('b', "*!*@x");
        Assert.Empty(l.Entries);
        Assert.Equal(("ban", "excepción", "invitación"), (BanListing.ModeLabel('b'), BanListing.ModeLabel('e'), BanListing.ModeLabel('I')));
    }
}
