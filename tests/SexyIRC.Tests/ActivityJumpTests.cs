using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class ActivityJumpTests
{
    [Fact]
    public async Task MentionsAndQueriesFirst_ThenChannels_OldestFirst()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev", "#ops");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":bob!u@h PRIVMSG #dev :uno");            // canal, el más antiguo
        h.Receive(":bob!u@h PRIVMSG #ops :nova: mira");     // mención
        h.Receive(":carol!u@h PRIVMSG nova :hola");         // privado
        Assert.Same(h.Buffer("#ops"), ActivityJump.Next(h.Manager));
        h.Manager.Active = ActivityJump.Next(h.Manager);
        Assert.Same(h.Buffer("carol"), ActivityJump.Next(h.Manager));
        h.Manager.Active = ActivityJump.Next(h.Manager);
        Assert.Same(h.Buffer("#dev"), ActivityJump.Next(h.Manager));
        h.Manager.Active = ActivityJump.Next(h.Manager);
        Assert.Null(ActivityJump.Next(h.Manager));
    }

    [Fact]
    public async Task ServerBuffer_IsSkipped()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":srv NOTICE nova :aviso del servidor");
        Assert.Null(ActivityJump.Next(h.Manager));
    }

    [Fact]
    public async Task ActiveBuffer_IsSkipped_EvenWithUnreadBeforeActivation()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Manager.Active = h.Buffer("#lobby");
        h.Receive(":bob!u@h PRIVMSG #dev :uno");
        Assert.Same(h.Buffer("#dev"), ActivityJump.Next(h.Manager));
        h.Manager.Active = h.Buffer("#dev");
        Assert.Null(ActivityJump.Next(h.Manager));
    }
}
