using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class IrcConnectionQuitTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Dispose_SendsQueuedQuitBeforeClosing()
    {
        await using var server = new FakeIrcServer();
        var conn = new IrcConnection(new IrcConnectionOptions { Host = "127.0.0.1", Port = server.Port, UseTls = false, Nick = "nova" });
        await conn.ConnectAsync();
        var peer = await server.AcceptAsync(Timeout);

        conn.Send("QUIT :bye");
        await conn.DisposeAsync();

        Assert.Equal("QUIT :bye", await peer.ReadLineAsync(Timeout));
    }

    [Fact]
    public async Task Dispose_NeverConnected_DoesNotThrow()
    {
        var conn = new IrcConnection(new IrcConnectionOptions { Host = "127.0.0.1", Port = 1, UseTls = false, Nick = "nova" });
        conn.Send("QUIT");
        await conn.DisposeAsync();
    }
}
