using SexyIRC.App.Model;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class NotificationTests
{
    private static async Task<(SessionHarness H, FakeNotifier N)> Setup(bool focused)
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        var n = new FakeNotifier();
        h.Manager.Notifier = n;
        h.Manager.WindowFocused = () => focused;
        return (h, n);
    }

    [Fact]
    public async Task MentionAndPrivate_WhileUnfocused_Notify_RateLimited()
    {
        var (h, n) = await Setup(focused: false);
        h.Receive(":bob!u@h PRIVMSG #lobby :nova: mira esto");
        Assert.Equal([("SexyIRC · #lobby", "bob: nova: mira esto")], n.Shown);
        h.Receive(":carol!u@h PRIVMSG nova :hola");             // within 10 s
        Assert.Single(n.Shown);
        h.Time.Advance(AlertPolicy.MinInterval);
        h.Receive(":carol!u@h PRIVMSG nova :\u0001ACTION saluda\u0001");
        Assert.Equal(("SexyIRC · carol", "* carol saluda"), n.Shown[^1]);
    }

    [Fact]
    public async Task Focused_NeverNotifies_EvenInAnotherBuffer()
    {
        var (h, n) = await Setup(focused: true);
        h.Manager.Active = h.Buffer("#dev");
        h.Receive(":bob!u@h PRIVMSG #lobby :nova: mira");
        h.Receive(":carol!u@h PRIVMSG nova :hola");
        Assert.Empty(n.Shown);
    }

    [Fact]
    public async Task PlainLines_Replay_AndSettingOff_DoNotNotify()
    {
        var (h, n) = await Setup(focused: false);
        h.Receive(":bob!u@h PRIVMSG #lobby :hola a todos");
        h.Receive(":srv BATCH +r chathistory nova");
        h.Receive("@batch=r;time=2026-10-28T11:00:00.000Z :bob!u@h PRIVMSG nova :antes");
        h.Receive(":srv BATCH -r");
        Assert.Empty(n.Shown);
        h.Config.Notifications = false;
        h.Receive(":bob!u@h PRIVMSG nova :ahora");
        Assert.Empty(n.Shown);
    }

    [Fact]
    public void Body_TruncatedOnOneLine()
    {
        var chan = new Buffer("homelab", "#lobby", BufferKind.Channel);
        var line = new BufferLine(DateTimeOffset.UnixEpoch, LineKind.Message, "bob", new string('x', 300) + "\nfin", false, false, true);
        var body = DesktopNotice.Body(chan, line);
        Assert.Equal(DesktopNotice.MaxBody, body.Length);
        Assert.StartsWith("bob: xxx", body);
        Assert.EndsWith("…", body);
        Assert.DoesNotContain('\n', DesktopNotice.Body(chan, line with { Text = "a\nb" }));
    }
}
