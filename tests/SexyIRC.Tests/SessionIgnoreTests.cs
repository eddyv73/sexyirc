using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class SessionIgnoreTests
{
    [Fact]
    public async Task Ignored_Privmsg_Notice_Ctcp_Invite_AreSilenced()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var chan = h.Buffer("#lobby");
        h.Session.ActiveBuffer = () => chan;
        Assert.True(h.Session.AddIgnore("bob!*@*"));
        h.Sent.Clear();
        int lines = chan.Lines.Count, server = h.Session.ServerBuffer.Lines.Count, buffers = h.Session.Buffers.Count;

        h.Receive(":bob!b@h PRIVMSG nova :hola");
        h.Receive(":bob!b@h PRIVMSG #lobby :hola");
        h.Receive(":bob!b@h NOTICE nova :aviso");
        h.Receive(":bob!b@h PRIVMSG nova :\u0001ACTION saluda\u0001");
        h.Receive(":bob!b@h PRIVMSG nova :\x01VERSION\x01");
        h.Receive(":bob!b@h NOTICE nova :\x01VERSION irssi\x01");
        h.Receive(":bob!b@h INVITE nova #otro");

        Assert.Equal(lines, chan.Lines.Count);
        Assert.Equal(server, h.Session.ServerBuffer.Lines.Count);
        Assert.Equal(buffers, h.Session.Buffers.Count);
        Assert.Empty(h.Sent);

        h.Receive(":carol!c@h PRIVMSG #lobby :hola");
        Assert.Contains("hola", h.Texts(chan));
        h.Receive(":carol!c@h PRIVMSG nova :\u0001VERSION\u0001");
        Assert.Contains("CTCP VERSION de carol", h.Texts(h.Session.ServerBuffer));
        Assert.Contains(h.Sent, l => l.StartsWith("NOTICE carol :\u0001VERSION SexyIRC ", StringComparison.Ordinal));
        h.Receive(":carol!c@h INVITE nova #otro");
        Assert.Contains("carol te invita a #otro — /join #otro", h.Texts(chan));
    }

    [Fact]
    public async Task Ignore_FollowsClientCasemapping_AndRemoveRestores()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Session.AddIgnore("nova[]!*@*");
        h.Receive(":NOVA{}!u@h PRIVMSG #lobby :oculto");
        Assert.DoesNotContain("oculto", h.Texts(h.Buffer("#lobby")));
        Assert.True(h.Session.RemoveIgnore("nova[]!*@*"));
        h.Receive(":NOVA{}!u@h PRIVMSG #lobby :visible");
        Assert.Contains("visible", h.Texts(h.Buffer("#lobby")));
    }

    [Fact]
    public async Task Ignore_IsSavedPerNetwork()
    {
        var h = await SessionHarness.ConnectedAsync();
        int before = h.Saves;
        Assert.True(h.Session.AddIgnore("bob!*@*"));
        Assert.False(h.Session.AddIgnore("bob!*@*"));
        Assert.Equal(before + 1, h.Saves);
        Assert.Equal(["bob!*@*"], h.Config.Networks[0].Ignores);
        Assert.True(h.Session.RemoveIgnore("bob!*@*"));
        Assert.False(h.Session.RemoveIgnore("bob!*@*"));
        Assert.Empty(h.Config.Networks[0].Ignores);
    }

    [Fact]
    public async Task Commands_ListAddRemove()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var chan = h.Buffer("#lobby");
        var p = new SexyIRC.App.Model.CommandProcessor(h.Manager);
        string Last(string cmd) { p.Execute(chan, cmd); return chan.Lines[^1].Text; }

        Assert.Equal("no ignoras a nadie", Last("/ignore"));
        Assert.Equal("ignorando bob!*@*", Last("/ignore bob"));
        Assert.Equal("ya ignoras bob!*@*", Last("/ignore bob"));
        Assert.Equal("ignorando *!*@x", Last("/ignore *@x"));
        Assert.Equal("ignorados: bob!*@* · *!*@x", Last("/ignore"));
        Assert.Equal("ya no ignoras bob!*@*", Last("/unignore bob"));
        Assert.Equal("no ignorabas bob!*@*", Last("/unignore bob"));
    }
}
