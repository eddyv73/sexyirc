using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class LineTextTests
{
    static readonly TimeSpan Mx = TimeSpan.FromHours(-6);
    static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("t-6", Mx, "t-6", "t-6");
    static readonly DateTimeOffset T = new(2026, 11, 27, 20, 3, 9, 400, TimeSpan.Zero);
    static BufferLine L(LineKind k, string nick, string text) => new(T, k, nick, text, false, false, false);

    [Fact] public void Body_PerKind()
    {
        Assert.Equal("<alice> hola", LineText.Body(L(LineKind.Message, "alice", "hola")));
        Assert.Equal("* alice saluda", LineText.Body(L(LineKind.Action, "alice", "saluda")));
        Assert.Equal("-bob- aviso", LineText.Body(L(LineKind.Notice, "bob", "aviso")));
        Assert.Equal("--> alice entró a #lobby", LineText.Body(L(LineKind.Join, "alice", "alice entró a #lobby")));
        Assert.Equal("<-- bob salió de #lobby", LineText.Body(L(LineKind.Part, "bob", "bob salió de #lobby")));
        Assert.Equal("-- alice da op a bob", LineText.Body(L(LineKind.Mode, "alice", "alice da op a bob")));
    }

    [Fact] public void ForCopy_UsesHourMinuteAndNoBar()
    {
        Assert.Equal("14:03 <alice> hola", LineText.ForCopy(L(LineKind.Message, "alice", "hola"), Zone));
        Assert.Equal("14:03 --> alice entró a #lobby", LineText.ForCopy(L(LineKind.Join, "alice", "alice entró a #lobby"), Zone));
        Assert.DoesNotContain("│", LineText.ForCopy(L(LineKind.Message, "alice", "hola"), Zone));
    }

    [Fact] public void ForLog_UsesSecondsInTheGivenOffset() =>
        Assert.Equal("[2026-11-27 14:03:09] <alice> hola", LineText.ForLog(L(LineKind.Message, "alice", "hola"), Mx));

    [Fact] public void LogHeader_CarriesTheOffset()
    {
        var h = LineText.LogHeader("homelab", "#lobby", Mx);
        Assert.Equal("-- log de #lobby en homelab · hora local UTC-06:00", h);
        Assert.True(LineText.TryParseOffset(h, out var off));
        Assert.Equal(Mx, off);
        Assert.EndsWith("UTC+00:00", LineText.LogHeader("homelab", "#lobby", TimeSpan.Zero));
        Assert.False(LineText.TryParseOffset("[2026-11-27 14:03:09] <alice> hola", out _));
    }

    [Theory]
    [InlineData(LineKind.Message, "alice", "hola > chau")]
    [InlineData(LineKind.Action, "alice", "saluda")]
    [InlineData(LineKind.Notice, "bob", "aviso")]
    public void ParseLog_RoundTripsChat(LineKind kind, string nick, string text)
    {
        var parsed = LineText.ParseLog(LineText.ForLog(L(kind, nick, text), Mx), Mx)!;
        Assert.Equal((kind, nick, text), (parsed.Kind, parsed.Nick, parsed.Text));
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 20, 3, 9, TimeSpan.Zero), parsed.Time);   // al segundo
        Assert.True(parsed.FromLog);
        Assert.False(parsed.IsHistory || parsed.IsMention || parsed.IsSelf);
    }

    [Fact] public void ParseLog_Events()
    {
        Assert.Equal(LineKind.Join, LineText.ParseLog("[2026-11-27 14:03:09] --> alice entró a #lobby", Mx)!.Kind);
        Assert.Equal(LineKind.Part, LineText.ParseLog("[2026-11-27 14:03:09] <-- bob salió de #lobby", Mx)!.Kind);
        var ev = LineText.ParseLog("[2026-11-27 14:03:09] -- alice da op a bob", Mx)!;
        Assert.Equal((LineKind.System, "alice da op a bob"), (ev.Kind, ev.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hola")]
    [InlineData("[2026-13-45 99:00:00] <alice> hola")]
    [InlineData("[2026-11-27 14:03:09]")]
    [InlineData("-- log de #lobby en homelab · hora local UTC-06:00")]
    public void ParseLog_RejectsMalformed(string line) => Assert.Null(LineText.ParseLog(line, Mx));
}
