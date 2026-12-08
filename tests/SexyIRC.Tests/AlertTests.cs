using SexyIRC.App.Model;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class AlertTests
{
    readonly ManualTimeProvider _time = new();
    static Buffer Chan() => new("homelab", "#lobby", BufferKind.Channel);
    static Buffer Query() => new("homelab", "bob", BufferKind.Query);
    BufferLine Line(LineKind k = LineKind.Message, bool mention = false, bool self = false, bool history = false, bool fromLog = false) =>
        new(_time.GetUtcNow(), k, "bob", "nova: hola", self, history, mention, fromLog);

    [Fact] public void Mention_Alerts_AtMostOncePer10s()
    {
        var p = new AlertPolicy(_time);
        Assert.True(p.ShouldAlert(Chan(), Line(mention: true), windowFocused: true, enabled: true));
        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.False(p.ShouldAlert(Chan(), Line(mention: true), true, true));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(p.ShouldAlert(Chan(), Line(mention: true), true, true));
    }

    [Fact] public void PrivateMessage_Alerts_ButNotPrivateNotice()
    {
        Assert.True(new AlertPolicy(_time).ShouldAlert(Query(), Line(), true, true));
        Assert.True(new AlertPolicy(_time).ShouldAlert(Query(), Line(LineKind.Action), true, true));
        Assert.False(new AlertPolicy(_time).ShouldAlert(Query(), Line(LineKind.Notice), true, true));
    }

    [Fact] public void NeverFor_History_Log_Self_PlainChannel_OrDisabled()
    {
        Assert.False(new AlertPolicy(_time).ShouldAlert(Chan(), Line(mention: true, history: true), true, true));
        Assert.False(new AlertPolicy(_time).ShouldAlert(Query(), Line(fromLog: true), true, true));
        Assert.False(new AlertPolicy(_time).ShouldAlert(Query(), Line(self: true), true, true));
        Assert.False(new AlertPolicy(_time).ShouldAlert(Chan(), Line(), true, true));
        Assert.False(new AlertPolicy(_time).ShouldAlert(Query(), Line(), true, enabled: false));
    }

    [Fact] public void OpenBuffer_Silent_OnlyWhileWindowFocused()
    {
        var q = Query();
        q.IsOpen = true;
        Assert.False(new AlertPolicy(_time).ShouldAlert(q, Line(), windowFocused: true, enabled: true));
        Assert.True(new AlertPolicy(_time).ShouldAlert(q, Line(), windowFocused: false, enabled: true));
    }

    [Fact] public async Task Session_PlaysForPrivate_NotForReplay_NotWhenOff()
    {
        var sound = new FakeAlertSound();
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(Sound: sound), "#lobby");
        h.Receive(":srv BATCH +r chathistory nova");
        h.Receive("@batch=r;time=2026-10-28T11:00:00.000Z :bob!u@h PRIVMSG nova :antes");
        h.Receive(":srv BATCH -r");
        Assert.Equal(0, sound.Plays);
        h.Receive(":bob!u@h PRIVMSG nova :hola");
        Assert.Equal(1, sound.Plays);
        h.Time.Advance(TimeSpan.FromSeconds(10));
        h.Config.Sound = false;
        h.Receive(":carol!u@h PRIVMSG #lobby :nova: mira");
        Assert.Equal(1, sound.Plays);
    }

    [Fact] public async Task Session_ActiveBufferWithFocus_Silent()
    {
        var sound = new FakeAlertSound();
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(Sound: sound), "#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":bob!u@h PRIVMSG #lobby :nova: hola");
        Assert.Equal(0, sound.Plays);
        h.Manager.WindowFocused = () => false;
        h.Time.Advance(TimeSpan.FromSeconds(10));
        h.Receive(":bob!u@h PRIVMSG #lobby :nova: otra");
        Assert.Equal(1, sound.Plays);
    }
}
