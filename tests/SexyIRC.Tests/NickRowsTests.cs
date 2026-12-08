using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class NickRowsTests
{
    [Fact]
    public void From_PrefixesAndNotes()
    {
        var rows = NickRows.From(
        [
            new IrcUser { Nick = "alice", Prefixes = "@" },
            new IrcUser { Nick = "root", Prefixes = "~" },
            new IrcUser { Nick = "bob", Prefixes = "+" },
            new IrcUser { Nick = "Nova", Prefixes = "" },
            new IrcUser { Nick = "dave", Prefixes = "%" },
        ], "nova");

        Assert.Equal(new NickRow("@", "alice", "op", false, true, false), rows[0]);
        Assert.Equal(new NickRow("@", "root", "op", false, true, false), rows[1]);
        Assert.Equal(new NickRow("+", "bob", "", false, false, true), rows[2]);
        Assert.Equal(new NickRow("", "Nova", "tú", true, false, false), rows[3]);
        Assert.Equal(new NickRow("%", "dave", "", false, false, false), rows[4]);
    }

    [Fact]
    public void From_MarksAwayMembers()
    {
        var rows = NickRows.From([new IrcUser { Nick = "bob", IsAway = true }, new IrcUser { Nick = "alice" }], "nova");
        Assert.True(rows[0].IsAway);
        Assert.False(rows[1].IsAway);
    }
}
