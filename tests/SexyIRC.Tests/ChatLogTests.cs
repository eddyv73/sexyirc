using SexyIRC.App.Model;
using SexyIRC.Core.Bouncer;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class ChatLogTests : IDisposable
{
    static readonly TimeSpan Mx = TimeSpan.FromHours(-6);
    static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("t-6", Mx, "t-6", "t-6");
    static readonly DateTimeOffset T = new(2026, 11, 27, 20, 3, 9, TimeSpan.Zero);
    readonly string _root = Directory.CreateTempSubdirectory("sexyirc-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    static BufferLine Msg(DateTimeOffset t, string nick, string text) => new(t, LineKind.Message, nick, text, false, false, false);

    [Fact] public void IsLogged_DccChat_IsNever() => Assert.False(ChatLog.IsLogged(new Buffer("homelab", "=bob", BufferKind.Query)));

    [Fact] public void Append_WritesHeaderThenLine()
    {
        var log = new ChatLog(_root, Zone);
        log.Append("homelab", "#lobby", Msg(new(2026, 11, 27, 20, 3, 9, TimeSpan.Zero), "alice", "hola"));
        var path = Path.Combine(_root, "homelab", "#lobby", "2026-11-27.log");
        Assert.Equal(path, log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27)));
        var lines = File.ReadAllLines(path);
        Assert.Equal("-- log de #lobby en homelab · hora local UTC-06:00", lines[0]);
        Assert.Equal("[2026-11-27 14:03:09] <alice> hola", lines[1]);
    }

    [Fact] public void Append_OwnerOnlyModes()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(_root, "logs");
        var log = new ChatLog(root, Zone);
        log.Append("homelab", "#lobby", Msg(T, "alice", "hola"));
        foreach (var dir in new[] { root, Path.Combine(root, "homelab"), Path.Combine(root, "homelab", "#lobby") })
            Assert.Equal(OwnerOnly.DirectoryMode, File.GetUnixFileMode(dir));
        Assert.Equal(OwnerOnly.FileMode, File.GetUnixFileMode(Directory.GetFiles(Path.Combine(root, "homelab", "#lobby")).Single()));
    }

    [Fact] public void Append_SkipsFromLogAndSystem()
    {
        var log = new ChatLog(_root, Zone);
        log.Append("homelab", "#lobby", Msg(T, "alice", "de log") with { FromLog = true });
        log.Append("homelab", "#lobby", Msg(T, "alice", "de sistema") with { Kind = LineKind.System });
        log.Append("homelab", "#lobby", Msg(T, "alice", "normal"));
        var text = File.ReadAllText(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27)));
        Assert.Contains("normal", text);
        Assert.DoesNotContain("de log", text);
        Assert.DoesNotContain("de sistema", text);
        Assert.False(ChatLog.ShouldLog(Msg(T, "a", "x") with { FromLog = true }));
        Assert.False(ChatLog.ShouldLog(Msg(T, "a", "x") with { Kind = LineKind.System }));
        Assert.True(ChatLog.ShouldLog(Msg(T, "a", "x")));
        Assert.True(ChatLog.ShouldLog(Msg(T, "a", "x") with { Kind = LineKind.Join }));
    }

    [Fact] public void Tail_Last200AcrossDays()
    {
        var log = new ChatLog(_root, Zone);
        var day1 = new DateTimeOffset(2026, 11, 26, 18, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 150; i++) log.Append("homelab", "#lobby", Msg(day1.AddSeconds(i), "alice", $"a{i}"));
        for (int i = 0; i < 100; i++) log.Append("homelab", "#lobby", Msg(day1.AddDays(1).AddSeconds(i), "bob", $"b{i}"));
        var tail = log.Tail("homelab", "#lobby");
        Assert.Equal(200, tail.Count);
        Assert.Equal("a50", tail[0].Text);
        Assert.Equal("b99", tail[^1].Text);
        Assert.All(tail, l => Assert.True(l.FromLog));
    }

    [Fact] public void Tail_SkipsMalformedLinesAndMissingFolders()
    {
        var log = new ChatLog(_root, Zone);
        Assert.Empty(log.Tail("homelab", "#nada"));
        log.Append("homelab", "#lobby", Msg(T, "alice", "hola"));
        File.AppendAllText(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27)), "basura\n[mal] <x> y\n");
        Assert.Equal(["hola"], log.Tail("homelab", "#lobby").Select(l => l.Text));
    }

    [Fact] public void Tail_ReadsOnlyTheEndOfBigFiles()
    {
        var log = new ChatLog(_root, Zone);
        var path = log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27));
        log.Append("homelab", "#lobby", Msg(T, "alice", "primera"));
        string filler = new('x', 400);
        File.AppendAllLines(path, Enumerable.Range(0, 1000).Select(i => $"[2026-11-27 14:04:00] <bob> {i} {filler}"));
        var tail = log.Tail("homelab", "#lobby", 5);
        Assert.Equal(5, tail.Count);
        Assert.StartsWith("995 ", tail[0].Text);
        Assert.StartsWith("999 ", tail[^1].Text);
    }

    [Fact] public void Contains_SameSecondNickAndText()
    {
        var log = new ChatLog(_root, Zone);
        log.Append("homelab", "#lobby", Msg(T.AddMilliseconds(400), "alice", "hola"));
        Assert.True(log.Contains("homelab", "#lobby", Msg(T, "alice", "hola")));
        Assert.False(log.Contains("homelab", "#lobby", Msg(T.AddSeconds(1), "alice", "hola")));
        Assert.False(log.Contains("homelab", "#lobby", Msg(T, "bob", "hola")));
        Assert.False(log.Contains("homelab", "#lobby", Msg(T, "alice", "hola!")));
        Assert.True(new ChatLog(_root, Zone).Contains("homelab", "#lobby", Msg(T, "alice", "hola")));
    }

    [Fact] public void Contains_LooksInTheLinesOwnDay()
    {
        var log = new ChatLog(_root, Zone);
        var lateYesterday = new DateTimeOffset(2026, 11, 27, 5, 59, 59, TimeSpan.Zero);
        log.Append("homelab", "#lobby", Msg(lateYesterday, "alice", "casi medianoche"));
        log.Append("homelab", "#lobby", Msg(lateYesterday.AddSeconds(2), "bob", "ya es hoy"));
        Assert.True(File.Exists(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 26))));
        Assert.True(File.Exists(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27))));
        Assert.True(log.Contains("homelab", "#lobby", Msg(lateYesterday, "alice", "casi medianoche")));
    }

    [Fact] public void Contains_WorksForEvents()
    {
        var log = new ChatLog(_root, Zone);
        var join = new BufferLine(T, LineKind.Join, "alice", "alice entró a #lobby", false, false, false);
        log.Append("homelab", "#lobby", join);
        Assert.True(new ChatLog(_root, Zone).Contains("homelab", "#lobby", join));
    }

    [Theory]
    [InlineData("#Lobby", "#lobby")]
    [InlineData("#a/b", "#a_b")]
    [InlineData("..", "_.")]
    [InlineData("../etc", "_._etc")]
    [InlineData("con", "_con")]
    [InlineData("#españa", "#españa")]
    [InlineData("", "_")]
    public void SafeName_Cases(string name, string expected) => Assert.Equal(expected, ChatLog.SafeName(name));

    [Fact] public void PathFor_StaysUnderRoot()
    {
        var log = new ChatLog(_root, Zone);
        foreach (var bad in new[] { "../../x", "/etc/passwd", "a\\b", "..\\..", "\0" })
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar,
                Path.GetFullPath(log.PathFor(bad, bad, new DateOnly(2026, 11, 27))));
    }

    [Fact] public void Append_UnwritableRoot_DoesNotThrow()
    {
        var file = Path.Combine(_root, "soy-un-archivo");
        File.WriteAllText(file, "");
        var errors = new List<Exception>();
        var log = new ChatLog(file, Zone, (_, ex) => errors.Add(ex));
        log.Append("homelab", "#lobby", Msg(T, "alice", "hola"));
        log.Append("homelab", "#lobby", Msg(T, "alice", "otra"));
        Assert.Single(errors);
        Assert.Empty(log.Tail("homelab", "#lobby"));
        Assert.False(log.Contains("homelab", "#lobby", Msg(T, "alice", "hola")));
    }

    [Fact] public void IsLogged_ChannelsAndQueriesButNotServices()
    {
        Assert.True(ChatLog.IsLogged(new Buffer("homelab", "#lobby", BufferKind.Channel)));
        Assert.True(ChatLog.IsLogged(new Buffer("homelab", "bob", BufferKind.Query)));
        Assert.False(ChatLog.IsLogged(new Buffer("homelab", "homelab", BufferKind.Server)));
        foreach (var svc in new[] { "NickServ", "ChanServ", "nickserv", "OperServ", "*status", "NickServ@services.example", "ChanServ@x", "NickServ!svc@host" })
            Assert.False(ChatLog.IsLogged(new Buffer("homelab", svc, BufferKind.Query)));
        Assert.True(ChatLog.IsLogged(new Buffer("homelab", "alice@x", BufferKind.Query)));
    }

    [Fact] public void Append_StripsControlCharsSoOneLineStaysOneLine()
    {
        var log = new ChatLog(_root, Zone);
        log.Append("homelab", "#lobby", Msg(T, "alice", "uno\r\n[2026-11-27 14:03:09] <bob> falso\0fin"));
        var lines = File.ReadAllLines(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27)));
        Assert.Equal(2, lines.Length);
        Assert.Equal("[2026-11-27 14:03:09] <alice> uno[2026-11-27 14:03:09] <bob> falsofin", lines[1]);
        Assert.Single(log.Tail("homelab", "#lobby"));
    }

    [Fact] public void Append_SkipsMessageNoticeActionWithEmptyNick()
    {
        var log = new ChatLog(_root, Zone);
        foreach (var k in new[] { LineKind.Message, LineKind.Notice, LineKind.Action })
            log.Append("homelab", "#lobby", Msg(T, "", "x") with { Kind = k });
        Assert.False(File.Exists(log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27))));
    }

    [Fact] public void Append_KeepsTheExistingFilesOffsetWhenZoneChanges()
    {
        new ChatLog(_root, Zone).Append("homelab", "#lobby", Msg(T, "alice", "uno"));
        var zone5 = TimeZoneInfo.CreateCustomTimeZone("t-5", TimeSpan.FromHours(-5), "t-5", "t-5");
        var log = new ChatLog(_root, zone5);
        log.Append("homelab", "#lobby", Msg(T.AddSeconds(5), "alice", "dos"));
        var path = log.PathFor("homelab", "#lobby", new DateOnly(2026, 11, 27));
        var lines = File.ReadAllLines(path);
        Assert.Contains("UTC-06:00", lines[0]);
        Assert.Equal("[2026-11-27 14:03:14] <alice> dos", lines[2]);
        var tail = log.Tail("homelab", "#lobby");
        Assert.Equal(T.AddSeconds(5), tail[^1].Time);
        Assert.True(log.Contains("homelab", "#lobby", Msg(T.AddSeconds(5), "alice", "dos")));
    }

    [Fact] public void IsLogged_QueryWithComma_IsNever() =>
        Assert.False(ChatLog.IsLogged(new Buffer("homelab", "NickServ,bob", BufferKind.Query)));
    [Fact] public void ShouldLog_NoLog_IsFalse() =>
        Assert.False(ChatLog.ShouldLog(new BufferLine(DateTimeOffset.UtcNow, LineKind.Message, "nova", "x", true, false, false, NoLog: true)));
}
