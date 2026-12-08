using SexyIRC.Bouncer.History;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class HistoryStoreTests : IDisposable
{
    private const string Net = "homelab";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sexyirc-hist-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static IrcMessage Msg(string time, string text, string prefix = "n!u@h", string target = "#lobby", string? msgid = null)
    {
        string tags = msgid is null ? $"@time={time}" : $"@time={time};msgid={msgid}";
        return IrcMessageParser.Parse($"{tags} :{prefix} PRIVMSG {target} :{text}");
    }

    private static string[] Texts(IEnumerable<IrcMessage> ms) => ms.Select(m => m.Parameters[^1]).ToArray();

    [Fact]
    public void Append_ThenReadSince_ReturnsOnlyNewer()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "uno")));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:01.000Z", "dos")));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:02.000Z", "tres")));

        var got = s.ReadSince(Net, "#lobby", DateTimeOffset.Parse("2026-10-27T10:00:01.000Z"));

        Assert.Equal(["tres"], Texts(got));
        Assert.Equal("2026-10-27T10:00:02.000Z", got[0].Tags["time"]);
        Assert.Equal("n!u@h", got[0].Prefix);
    }

    [Fact]
    public void Append_WithoutTimeTag_StampsUtcTime()
    {
        var s = new HistoryStore(_root);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.True(s.Append(Net, "#lobby", IrcMessageParser.Parse(":n!u@h PRIVMSG #lobby :hola")));

        var got = Assert.Single(s.ReadLast(Net, "#lobby", 10));
        string time = got.Tags["time"]!;
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", time);
        Assert.True(DateTimeOffset.Parse(time) >= before);
    }

    [Fact]
    public void Append_DifferentCase_SameTarget()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#Lobby", Msg("2026-10-27T10:00:00.000Z", "a", target: "#Lobby")));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:01.000Z", "b")));

        Assert.Equal(["a", "b"], Texts(s.ReadLast(Net, "#lobby", 10)));
        Assert.Equal(["#lobby"], s.Targets(Net));
    }

    [Fact]
    public void Append_DuplicateMsgId_ReturnsFalse()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "a", msgid: "abc")));
        Assert.False(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:05.000Z", "otro", msgid: "abc")));

        Assert.Equal(["a"], Texts(s.ReadLast(Net, "#lobby", 10)));
    }

    [Fact]
    public void Append_DuplicateTimeSourceText_ReturnsFalse()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola")));
        Assert.False(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola")));
        // Same time and text from another source, or another text, is not a duplicate.
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola", prefix: "x!u@h")));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "adios")));

        Assert.Equal(3, s.ReadLast(Net, "#lobby", 10).Count);
    }

    [Fact]
    public void ReadLast_SpansMultipleDays()
    {
        var s = new HistoryStore(_root);
        s.Append(Net, "#lobby", Msg("2026-10-25T23:00:00.000Z", "d1a"));
        s.Append(Net, "#lobby", Msg("2026-10-25T23:30:00.000Z", "d1b"));
        s.Append(Net, "#lobby", Msg("2026-10-26T12:00:00.000Z", "d2"));
        s.Append(Net, "#lobby", Msg("2026-10-27T00:00:01.000Z", "d3a"));
        s.Append(Net, "#lobby", Msg("2026-10-27T00:00:02.000Z", "d3b"));

        Assert.Equal(["d1b", "d2", "d3a", "d3b"], Texts(s.ReadLast(Net, "#lobby", 4)));
        Assert.Equal(5, s.ReadLast(Net, "#lobby", 100).Count);
        Assert.Empty(s.ReadLast(Net, "#lobby", 0));
        Assert.Equal(["d2", "d3a", "d3b"], Texts(s.ReadSince(Net, "#lobby", DateTimeOffset.Parse("2026-10-25T23:30:00.000Z"))));
    }

    [Fact]
    public void Prune_RemovesOldDaysOnly()
    {
        var s = new HistoryStore(_root);
        s.Append(Net, "#lobby", Msg("2026-10-25T10:00:00.000Z", "old1"));
        s.Append(Net, "#lobby", Msg("2026-10-26T10:00:00.000Z", "old2"));
        s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "keep"));
        s.Append(Net, "#otro", Msg("2026-10-20T10:00:00.000Z", "gone", target: "#otro"));

        s.Prune(DateTimeOffset.Parse("2026-10-27T05:00:00.000Z"));

        string dir = Path.Combine(_root, Net, "#lobby");
        Assert.Equal(["2026-10-27.log"], Directory.GetFiles(dir).Select(p => Path.GetFileName(p)!).ToArray());
        Assert.Equal(["keep"], Texts(s.ReadLast(Net, "#lobby", 10)));
        Assert.Empty(s.ReadLast(Net, "#otro", 10));
    }

    [Fact]
    public void Target_WithSlash_IsEscapedInPath()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "a/b", Msg("2026-10-27T10:00:00.000Z", "x", target: "a/b")));
        Assert.True(s.Append(Net, "..", Msg("2026-10-27T10:00:00.000Z", "y", target: "..")));

        Assert.True(File.Exists(Path.Combine(_root, Net, "a%2Fb", "2026-10-27.log")));
        Assert.True(File.Exists(Path.Combine(_root, Net, "%2E%2E", "2026-10-27.log")));
        Assert.Equal(["..", "a/b"], s.Targets(Net));
        Assert.Equal(["x"], Texts(s.ReadLast(Net, "a/b", 10)));
        // Nothing escaped the root.
        Assert.Equal([Net], Directory.GetDirectories(_root).Select(p => Path.GetFileName(p)!).ToArray());
    }

    [Fact]
    public void Survives_NewInstance()
    {
        var first = new HistoryStore(_root);
        first.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "persist", msgid: "m1"));
        first.Append(Net, "#lobby", Msg("2026-10-27T10:00:01.000Z", "too"));

        var second = new HistoryStore(_root);
        Assert.Equal(["persist", "too"], Texts(second.ReadLast(Net, "#lobby", 10)));
        // The dedupe index is rebuilt lazily from disk.
        Assert.False(second.Append(Net, "#lobby", Msg("2026-10-27T10:00:09.000Z", "again", msgid: "m1")));
        Assert.False(second.Append(Net, "#lobby", Msg("2026-10-27T10:00:01.000Z", "too")));
        Assert.Equal(["#lobby"], second.Targets(Net));
    }

    [Fact]
    public async Task ConcurrentAppendAndRead_LosesNothing()
    {
        var s = new HistoryStore(_root);
        var start = DateTimeOffset.Parse("2026-10-27T10:00:00.000Z");
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
                Assert.True(s.Append(Net, "#lobby", Msg(start.AddMilliseconds(i).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), $"w{w}-{i}")));
        })).ToArray();
        var reader = Task.Run(() =>
        {
            while (!writers.All(t => t.IsCompleted))
                foreach (var m in s.ReadSince(Net, "#lobby", start.AddSeconds(-1)))
                    Assert.StartsWith("w", m.Parameters[^1]);
        });
        await Task.WhenAll(writers);
        await reader;

        Assert.Equal(800, s.ReadLast(Net, "#lobby", 10_000).Count);
    }

    [Fact]
    public void Append_AfterTornTrailingLine_StoresMessageIntact()
    {
        string dir = Path.Combine(_root, Net, "#lobby");
        Directory.CreateDirectory(dir);
        // Simulates a power cut mid-write: a complete line followed by a partial one with no '\n'.
        File.WriteAllText(Path.Combine(dir, "2026-10-27.log"),
            "@time=2026-10-27T10:00:00.000Z :n!u@h PRIVMSG #lobby :entero\n" +
            "@time=2026-10-27T10:00:01.000Z :n!u@h PRIVMSG #lobby :cort");

        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:02.000Z", "nuevo", msgid: "n1")));

        var got = s.ReadLast(Net, "#lobby", 10);
        Assert.Equal(["entero", "nuevo"], Texts(got));
        Assert.Equal("2026-10-27T10:00:02.000Z", got[1].Tags["time"]);
        Assert.Equal("n1", got[1].Tags["msgid"]);
        // A fresh instance rebuilds a correct dedupe index from the repaired file.
        Assert.False(new HistoryStore(_root).Append(Net, "#lobby", Msg("2026-10-27T10:00:02.000Z", "nuevo", msgid: "n1")));
    }

    [Fact]
    public void Append_AfterFutureDatedMessage_KeepsCurrentIndexInMemory()
    {
        var s = new HistoryStore(_root);
        var now = DateTimeOffset.UtcNow;
        string T(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

        Assert.True(s.Append(Net, "#lobby", Msg(T(now.AddDays(400)), "futuro")));
        Assert.True(s.Append(Net, "#lobby", Msg(T(now), "m0")));
        int loads = s.IndexLoads;
        for (int i = 1; i < 5; i++)
            Assert.True(s.Append(Net, "#lobby", Msg(T(now.AddMilliseconds(i)), $"m{i}")));
        Assert.False(s.Append(Net, "#lobby", Msg(T(now.AddMilliseconds(2)), "m2")));

        Assert.Equal(loads, s.IndexLoads);   // today's/yesterday's index were not re-read from disk
    }

    [Fact]
    public void Append_PartAndJoinInSameMillisecond_BothStored()
    {
        var s = new HistoryStore(_root);
        const string t = "2026-10-27T10:00:00.000Z";
        Assert.True(s.Append(Net, "#c", IrcMessageParser.Parse($"@time={t} :me!u@h PART #c")));
        Assert.True(s.Append(Net, "#c", IrcMessageParser.Parse($"@time={t} :me!u@h JOIN #c")));

        Assert.Equal(["PART", "JOIN"], s.ReadLast(Net, "#c", 10).Select(m => m.Command));
    }

    [Fact]
    public void Append_MultiTargetKick_StoresEachKick()
    {
        var s = new HistoryStore(_root);
        const string t = "2026-10-27T10:00:00.000Z";
        Assert.True(s.Append(Net, "#c", IrcMessageParser.Parse($"@time={t} :op!o@h KICK #c a :fuera")));
        Assert.True(s.Append(Net, "#c", IrcMessageParser.Parse($"@time={t} :op!o@h KICK #c b :fuera")));

        Assert.Equal(["a", "b"], s.ReadLast(Net, "#c", 10).Select(m => m.Parameters[1]));
    }

    [Fact]
    public void Append_DifferentMsgIds_SameTimeAndText_BothStored()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola", msgid: "m1")));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola", msgid: "m2")));
        Assert.False(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola", msgid: "m2")));

        Assert.Equal(2, s.ReadLast(Net, "#lobby", 10).Count);
        // Also after the index is rebuilt from disk.
        Assert.True(new HistoryStore(_root).Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "hola", msgid: "m3")));
    }

    [Fact]
    public void Append_StampedByBouncer_IdenticalLinesInSameMillisecond_BothStored()
    {
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "pegado"), stampedByBouncer: true));
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "pegado"), stampedByBouncer: true));

        Assert.Equal(["pegado", "pegado"], Texts(s.ReadLast(Net, "#lobby", 10)));
    }

    [Fact]
    public void Append_WithoutTimeTag_IdenticalLines_BothStored()
    {
        var s = new HistoryStore(_root);
        for (int i = 0; i < 20; i++)
            Assert.True(s.Append(Net, "#lobby", IrcMessageParser.Parse(":n!u@h PRIVMSG #lobby :igual")));

        Assert.Equal(20, s.ReadLast(Net, "#lobby", 100).Count);
    }

    [Fact]
    public void Append_CreatesOwnerOnlyDirectoriesAndFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = new HistoryStore(_root);
        Assert.True(s.Append(Net, "#lobby", Msg("2026-10-27T10:00:00.000Z", "privado")));

        const UnixFileMode dirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string netDir = Path.Combine(_root, Net);
        string targetDir = Path.Combine(netDir, "#lobby");
        Assert.Equal(dirMode, File.GetUnixFileMode(_root));
        Assert.Equal(dirMode, File.GetUnixFileMode(netDir));
        Assert.Equal(dirMode, File.GetUnixFileMode(targetDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(targetDir, "2026-10-27.log")));
    }
}
