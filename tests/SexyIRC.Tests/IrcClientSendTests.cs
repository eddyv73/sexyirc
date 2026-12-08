using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcClientSendTests
{
    private static (IrcClient C, List<string> Sent) Create()
    {
        List<string> sent = [];
        return (new IrcClient(new IrcConnectionOptions { Host = "irc.example.org", Nick = "nova" }, sent.Add), sent);
    }

    [Fact]
    public void Send_CutsAtFirstLineBreak()
    {
        var (c, sent) = Create();
        c.Send("PRIVMSG #x :a\r\nQUIT :bye");
        Assert.Equal(["PRIVMSG #x :a"], sent);
    }

    [Fact]
    public void Send_CutsAtNul()
    {
        var (c, sent) = Create();
        c.Send("PRIVMSG #x :a\0b");
        Assert.Equal(["PRIVMSG #x :a"], sent);
    }

    [Fact]
    public void Send_LineStartingWithBreak_SendsNothing()
    {
        var (c, sent) = Create();
        c.Send("\nQUIT :bye");
        Assert.Empty(sent);
    }
}
