using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>The local log wired into the sessions. Temp folders only.</summary>
public class SessionLogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sexyirc-test-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task ChannelMessages_AreWritten()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        h.Receive(":alice!u@h PRIVMSG #lobby :hola");
        var file = File.ReadAllLines(Path.Combine(_root, "homelab", "#lobby", "2026-10-28.log"));
        Assert.Contains("[2026-10-28 12:00:00] <alice> hola", file);
        Assert.Contains(file, l => l.EndsWith("--> nova entró a #lobby", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NothingSentToServices_IsWritten()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        h.Session.Send(h.Session.OpenQuery("NickServ"), "identify secreto");
        h.Receive(":nova!u@h PRIVMSG NickServ :identify secreto");     // eco
        h.Receive(":NickServ!s@services NOTICE nova :Password accepted");
        Assert.False(Directory.Exists(Path.Combine(_root, "homelab", "nickserv")));
        Assert.DoesNotContain(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories),
            f => File.ReadAllText(f).Contains("secreto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SystemLines_AreNotWritten()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        h.Receive(":bob!u@h KICK #lobby nova :fuera");
        h.Session.Send(h.Buffer("#lobby"), "hola");                    // "no estás en #lobby · …" (System)
        var text = File.ReadAllText(Path.Combine(_root, "homelab", "#lobby", "2026-10-28.log"));
        Assert.Contains("bob echó a nova", text);
        Assert.DoesNotContain("no estás en", text);
    }

    [Fact]
    public async Task FirstOpen_LoadsTailDimmed()
    {
        var pre = new ChatLog(_root, TimeZoneInfo.Utc);
        var t = new DateTimeOffset(2026, 10, 27, 20, 0, 0, TimeSpan.Zero);
        pre.Append("homelab", "#dev", new BufferLine(t, LineKind.Message, "alice", "uno", false, false, false));
        pre.Append("homelab", "#dev", new BufferLine(t.AddMinutes(1), LineKind.Message, "bob", "dos", false, false, false));
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root));
        h.Receive(":nova!u@h JOIN #dev");
        var lines = h.Buffer("#dev").Lines;
        Assert.Equal(["uno", "dos"], lines.Take(2).Select(l => l.Text));
        Assert.All(lines.Take(2), l => Assert.True(l.FromLog));
        Assert.False(lines[2].FromLog);                                 // el JOIN de ahora
        Assert.Equal(0, h.Buffer("#dev").Unread);
    }

    [Fact]
    public async Task BouncerReplay_AlreadyInLog_IsDropped()
    {
        var pre = new ChatLog(_root, TimeZoneInfo.Utc);
        pre.Append("homelab", "#lobby", new BufferLine(new(2026, 10, 28, 11, 59, 30, TimeSpan.Zero),
            LineKind.Message, "alice", "hola", false, false, false));
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        h.Receive(":srv BATCH +r chathistory #lobby");
        h.Receive("@batch=r;time=2026-10-28T11:59:30.250Z :alice!u@h PRIVMSG #lobby :hola");
        h.Receive("@batch=r;time=2026-10-28T11:59:40.000Z :bob!u@h PRIVMSG #lobby :nuevo");
        h.Receive(":srv BATCH -r");
        var lobby = h.Buffer("#lobby");
        Assert.Single(lobby.Lines, l => l.Text == "hola");
        Assert.True(lobby.Lines.Single(l => l.Text == "nuevo").IsHistory);
        Assert.Contains("[2026-10-28 11:59:40] <bob> nuevo",
            File.ReadAllLines(Path.Combine(_root, "homelab", "#lobby", "2026-10-28.log")));
    }

    [Fact]
    public async Task LogOff_NoWritesNoLoad()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root));
        h.Config.Log = false;
        h.Receive(":nova!u@h JOIN #lobby");
        h.Receive(":alice!u@h PRIVMSG #lobby :hola");
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task NoLog_WhenManagerHasNone()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":alice!u@h PRIVMSG #lobby :hola");
        Assert.Null(h.Log);
        Assert.Null(h.Session.Log);                                     // la sesión no recibió ningún ChatLog
    }

    [Fact]
    public async Task RawToServicesAndNick_NoEchoIsWritten()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        Assert.True(h.Session.SendRaw("PRIVMSG NickServ,bob :identify secreto"));
        h.Receive(":nova!u@h PRIVMSG NickServ,bob :identify secreto");   // eco con la lista entera
        h.Receive(":nova!u@h PRIVMSG bob :identify secreto");            // eco por destino
        h.Receive(":nova!u@h PRIVMSG bob :hola");                        // lo siguiente sí se guarda
        Assert.DoesNotContain(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories),
            f => File.ReadAllText(f).Contains("secreto", StringComparison.Ordinal));
        Assert.Contains(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories),
            f => File.ReadAllText(f).Contains("<nova> hola", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ColoredMessage_KeepsCodesOnScreen_PlainInLog()
    {
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(_root), "#lobby");
        h.Receive(":alice!u@h PRIVMSG #lobby :\u00034rojo\u0003 y \u0002negrita");
        var line = h.Buffer("#lobby").Lines[^1];
        Assert.Equal("rojo y negrita", line.Text);
        Assert.Equal("\u00034rojo\u0003 y \u0002negrita", line.Formatted);
        Assert.Null(h.Buffer("#lobby").Lines[0].Formatted);             // el JOIN no lleva códigos
        var file = File.ReadAllText(Path.Combine(_root, "homelab", "#lobby", "2026-10-28.log"));
        Assert.Contains("<alice> rojo y negrita", file);
        Assert.DoesNotContain(file, c => c is '\u0003' or '\u0002');   // per char: a culture-aware substring search ignores control characters
    }
}
