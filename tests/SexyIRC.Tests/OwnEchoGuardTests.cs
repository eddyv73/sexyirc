using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class OwnEchoGuardTests
{
    [Fact] public void ExpectIfServices_GuardsTheOtherTargetsOnce()
    {
        var t = new ManualTimeProvider();
        var g = new OwnEchoGuard(t);
        Assert.True(g.ExpectIfServices("PRIVMSG", "NickServ,bob", "identify pw"));
        Assert.True(g.Consume("PRIVMSG", "BOB", "identify pw"));
        Assert.False(g.Consume("PRIVMSG", "bob", "identify pw"));          // solo una vez
        Assert.False(g.ExpectIfServices("PRIVMSG", "alice,bob", "hola"));   // sin servicios no espera nada
        Assert.False(g.Consume("PRIVMSG", "alice", "hola"));
    }

    [Fact] public void Expired_IsNotConsumed()
    {
        var t = new ManualTimeProvider();
        var g = new OwnEchoGuard(t);
        g.Expect("NOTICE", "bob", "x");
        t.Advance(TimeSpan.FromSeconds(31));
        Assert.False(g.Consume("NOTICE", "bob", "x"));
    }
}
