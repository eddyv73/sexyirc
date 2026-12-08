using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class NotifyTrackerTests
{
    [Fact] public void Monitor_WhenItFits()
    {
        var t = new NotifyTracker();
        Assert.Equal(["MONITOR + alice,bob"], t.Start(["alice", "bob"], monitor: true, monitorLimit: 100));
        Assert.Equal(NotifyMode.Monitor, t.Mode);
        Assert.Equal([new NotifyChange("bob", true)], t.OnMonitor(true, "bob!b@h"));
        Assert.Empty(t.OnMonitor(true, "bob!b@h"));                       // repetida: nada
        Assert.Equal([new NotifyChange("bob", false)], t.OnMonitor(false, "bob"));
        Assert.Empty(t.Poll(["alice", "bob"], refreshMonitor: false));
        Assert.Equal(["MONITOR + alice,bob"], t.Poll(["alice", "bob"], refreshMonitor: true));
    }

    [Fact] public void Ison_WithoutMonitor_OrOverTheLimit()
    {
        var t = new NotifyTracker();
        Assert.Equal(["ISON alice bob"], t.Start(["alice", "bob"], monitor: true, monitorLimit: 1));
        Assert.Equal(NotifyMode.Ison, t.Mode);
        Assert.Equal([new NotifyChange("bob", true)], t.OnIson("bob"));   // primera respuesta: solo quién está
        Assert.Equal(["ISON alice bob"], t.Poll(["alice", "bob"], false));
        Assert.Equal([new NotifyChange("bob", false)], t.OnIson(""));
    }

    [Fact] public void Ison_ChunksOf20_AndForeignReplyIgnored()
    {
        var t = new NotifyTracker();
        var nicks = Enumerable.Range(1, 25).Select(i => $"bob{i}").ToList();
        var lines = t.Start(nicks, monitor: false, monitorLimit: 0);
        Assert.Equal(2, lines.Count);
        Assert.Equal(21, lines[0].Split(' ').Length);                     // "ISON" + 20
        Assert.Empty(t.OnIson("carol"));                                  // no es de este trozo: no lo consume
        Assert.Equal([new NotifyChange("bob1", true)], t.OnIson("bob1")); // el trozo sigue pendiente
    }

    [Fact] public void UnrequestedIson_ChangesNothing()
    {
        var t = new NotifyTracker();
        Assert.Empty(t.OnIson("bob"));
        t.Start(["bob"], false, 0);
        t.OnIson("bob");
        Assert.Empty(t.OnIson(""));                                       // nada pendiente
        Assert.Contains("bob", t.Online);
    }

    [Fact] public void MonitorFull_SwitchesToIson()
    {
        var t = new NotifyTracker();
        t.Start(["alice", "bob"], true, 0);
        Assert.Equal(["ISON alice bob"], t.OnMonitorFull(["alice", "bob"]));
        Assert.Equal(NotifyMode.Ison, t.Mode);
    }

    [Fact] public void LongNicks_EveryLineFitsTheIrcLimit()
    {
        var t = new NotifyTracker();
        var nicks = Enumerable.Range(1, 20).Select(i => $"{i:00}" + new string('x', 62)).ToList();
        var ison = t.Start(nicks, monitor: false, monitorLimit: 0);
        Assert.True(ison.Count > 1);
        Assert.All(ison, l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 510));
        var mon = new NotifyTracker().Start(nicks, monitor: true, monitorLimit: 0);
        Assert.All(mon, l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 510));
    }

    [Fact] public void UnansweredChunk_DoesNotBlockLaterReplies()
    {
        var t = new NotifyTracker();
        t.Start(["alice"], false, 0);                                     // 417: this reply never comes
        t.Poll(["alice", "bob"], false);                                  // the next poll drops the stale chunk
        Assert.Equal([new NotifyChange("bob", true)], t.OnIson("bob"));
    }

    [Theory]
    [InlineData("")] [InlineData("a,b")] [InlineData("a b")] [InlineData("#lobby")] [InlineData(":x")]
    public void InvalidNicks(string nick) => Assert.False(NotifyTracker.IsValidNick(nick));

    [Fact] public void Stop_ForgetsSilently()
    {
        var t = new NotifyTracker();
        t.Start(["bob"], true, 0);
        t.OnMonitor(true, "bob");
        t.Stop();
        Assert.Equal((NotifyMode.Off, 0), (t.Mode, t.Online.Count));
    }
}
