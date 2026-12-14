using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcJoinTests
{
    [Theory]
    [InlineData("#a", "#a", null)]
    [InlineData(" #a:clave ", "#a", "clave")]
    [InlineData("#a clave", "#a", "clave")]
    [InlineData("#a:", "#a", null)]
    public void Parse(string entry, string channel, string? key) =>
        Assert.Equal(new JoinTarget(channel, key), IrcJoin.Parse(entry));

    [Fact]
    public void Parse_Empty_IsNull() => Assert.Null(IrcJoin.Parse("  "));

    [Fact]
    public void ParseAll_DropsDuplicates_KeepingAKey()
    {
        var all = IrcJoin.ParseAll(["#a", "#B", "#A:k", "#b", "bad,name"]);
        Assert.Equal([new JoinTarget("#a", "k"), new JoinTarget("#B", null)], all);
    }

    [Fact]
    public void Lines_KeysLineUp()
    {
        var lines = IrcJoin.Lines([new("#a", null), new("#b", "kb"), new("#c", null), new("#d", "kd")]);
        Assert.Equal(["JOIN #b,#d,#a,#c kb,kd"], lines);
    }

    [Fact]
    public void Lines_LongListsAreSplit()
    {
        var many = Enumerable.Range(0, 100).Select(i => new JoinTarget($"#canal-numero-{i}", null)).ToList();
        var lines = IrcJoin.Lines(many);
        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(l.Length <= 410));
        Assert.Equal(100, lines.Sum(l => l["JOIN ".Length..].Split(',').Length));
    }

    [Fact]
    public void Lines_Nothing_NoLine() => Assert.Empty(IrcJoin.Lines([]));

    [Fact]
    public void ToString_IsTheAutojoinForm()
    {
        Assert.Equal("#a:k", new JoinTarget("#a", "k").ToString());
        Assert.Equal("#a", new JoinTarget("#a", null).ToString());
    }
}
