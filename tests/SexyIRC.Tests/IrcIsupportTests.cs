using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcIsupportTests
{
    private readonly List<string> sent = [];

    private IrcClient Create()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add, TimeProvider.System);
        c.StartRegistration();
        return c;
    }

    [Fact]
    public void Defaults_AreRfcSuperset()
    {
        var i = new IrcIsupport();
        Assert.Equal("~&@%+", i.PrefixChars);
        Assert.Equal('@', i.PrefixForMode('o'));
        Assert.Equal(3, i.MaxModes);
        Assert.Equal(CaseMapping.Rfc1459, i.CaseMapping);
    }

    [Fact]
    public void ChanTypes_DefaultThenAnnounced_ResetRestores()
    {
        var i = new IrcIsupport();
        Assert.Equal("#&", i.ChanTypes);
        i.Apply(["nova", "CHANTYPES=#", "are supported"]);
        Assert.Equal("#", i.ChanTypes);
        i.Reset();
        Assert.Equal("#&", i.ChanTypes);
    }

    [Fact]
    public void Apply_ReadsPrefixChanmodesModesCasemapping()
    {
        var i = new IrcIsupport();
        i.Apply(["nova", "PREFIX=(ov)@+", "CHANMODES=beI,k,l,imnpstr", "MODES=4", "CASEMAPPING=ascii", "are supported"]);
        Assert.Equal("@+", i.PrefixChars);
        Assert.Equal('\0', i.PrefixForMode('h'));
        Assert.Equal("imnpstr", i.FlagModes);
        Assert.Equal(4, i.MaxModes);
        Assert.Equal(CaseMapping.Ascii, i.CaseMapping);
    }

    [Fact]
    public void Apply_ModesWithoutValue_DefaultsToThree()
    {
        var i = new IrcIsupport();
        i.Apply(["nova", "MODES=6"]);
        i.Apply(["nova", "MODES"]);
        Assert.Equal(3, i.MaxModes);
    }

    [Fact]
    public void OrderPrefixes_SortsByRank() => Assert.Equal("@+", new IrcIsupport().OrderPrefixes("+@+"));

    [Fact]
    public void Rank_UnknownPrefix_IsMaxValue() => Assert.Equal(int.MaxValue, new IrcIsupport().Rank('x'));

    [Theory]
    [InlineData("Nova[]", "nova{}", true)]
    [InlineData("a~", "a^", true)]
    public void Rfc1459_FoldsBrackets(string a, string b, bool eq) =>
        Assert.Equal(eq, IrcCaseMapping.Equals(a, b, CaseMapping.Rfc1459));

    [Fact]
    public void Ascii_DoesNotFoldBrackets() => Assert.False(IrcCaseMapping.Equals("a[", "a{", CaseMapping.Ascii));

    [Fact]
    public void StrictRfc1459_DoesNotFoldTilde() => Assert.False(IrcCaseMapping.Equals("a~", "a^", CaseMapping.StrictRfc1459));

    [Fact]
    public void Parse_UnknownOrNull_IsRfc1459()
    {
        Assert.Equal(CaseMapping.Rfc1459, IrcCaseMapping.Parse(null));
        Assert.Equal(CaseMapping.Rfc1459, IrcCaseMapping.Parse("weird"));
        Assert.Equal(CaseMapping.StrictRfc1459, IrcCaseMapping.Parse("strict-rfc1459"));
    }

    [Fact]
    public void Client_IsupportResetOnReconnect()
    {
        var c = Create();
        c.Receive(":srv 005 nova PREFIX=(ov)@+ :are supported");
        Assert.Equal("@+", c.Isupport.PrefixChars);
        c.StartRegistration();
        Assert.Equal("~&@%+", c.Isupport.PrefixChars);
    }

    [Fact]
    public void Client_RaisesIsupportChanged()
    {
        var c = Create();
        int n = 0;
        c.IsupportChanged += (_, _) => n++;
        c.Receive(":srv 005 nova CASEMAPPING=ascii :are supported");
        Assert.Equal(1, n);
        Assert.Equal(CaseMapping.Ascii, c.CaseMapping);
    }

    [Fact] public void ToLower_Rfc1459_FoldsBracketsAndTilde() => Assert.Equal("a{}|^", IrcCaseMapping.ToLower("A[]\\~", CaseMapping.Rfc1459));

    [Fact] public void ToLower_StrictRfc1459_LeavesTilde() => Assert.Equal("a{}|~", IrcCaseMapping.ToLower("A[]\\~", CaseMapping.StrictRfc1459));

    [Fact] public void ToLower_Ascii_OnlyLowercasesLetters() => Assert.Equal("a[]\\~ñ", IrcCaseMapping.ToLower("A[]\\~ñ", CaseMapping.Ascii));

    [Fact] public void Monitor_WithLimit()
    {
        var i = new IrcIsupport();
        i.Apply(["nova", "MONITOR=100", "ELIST=cmntu"]);
        Assert.True(i.Monitor);
        Assert.Equal(100, i.MonitorLimit);
        Assert.Equal("CMNTU", i.Elist);
    }

    [Fact] public void Monitor_WithoutValue_IsUnlimited()
    {
        var i = new IrcIsupport();
        i.Apply(["nova", "MONITOR"]);
        Assert.True(i.Monitor);
        Assert.Equal(0, i.MonitorLimit);
    }

    [Fact] public void ChanModesAnnounced_OnlyWhenSent_AndReset()
    {
        var i = new IrcIsupport();
        Assert.False(i.ChanModesAnnounced);
        Assert.Equal("beI", i.ListModes);                 // el valor por defecto no cuenta como anunciado
        i.Apply(["nova", "CHANMODES=b,k,l,imnpst", "MONITOR=5"]);
        Assert.True(i.ChanModesAnnounced);
        Assert.Equal("b", i.ListModes);
        i.Reset();
        Assert.False(i.ChanModesAnnounced || i.Monitor);
        Assert.Equal(("", 0), (i.Elist, i.MonitorLimit));
    }
}
