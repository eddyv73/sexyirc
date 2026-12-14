using SexyIRC.App.Presentation;
using SexyIRC.App.Model;
using SexyIRC.Tests.Support;
using Xunit;

namespace SexyIRC.Tests;

public class PasteTests
{
    [Theory]
    [InlineData("hola", new[] { "hola" })]
    [InlineData("hola\n", new[] { "hola" })]
    [InlineData("\r\nhola\r\n\r\n", new[] { "hola" })]
    public void OneLine_IsInserted(string text, string[] lines)
    {
        var d = PastePolicy.Decide(text);
        Assert.Equal(PasteKind.Insert, d.Kind);
        Assert.Equal(lines, d.Lines);
    }

    [Fact] public void TwoToFive_AreSentSkippingBlankLines()
    {
        var d = PastePolicy.Decide("a\r\nb\rc\n\n  \nd\ne\n");
        Assert.Equal(PasteKind.SendLines, d.Kind);
        Assert.Equal(["a", "b", "c", "d", "e"], d.Lines);
    }

    [Fact] public void SixToFifty_AskFirst()
    {
        var d = PastePolicy.Decide("1\n2\n3\n4\n5\n6");
        Assert.Equal(PasteKind.Confirm, d.Kind);
        Assert.Equal(6, d.Lines.Count);
        Assert.Equal(PasteKind.Confirm, PastePolicy.Decide(string.Join("\n", Enumerable.Range(1, 50))).Kind);
        Assert.Equal("¿enviar 12 líneas en #lobby?", PastePolicy.Question(12, "#lobby"));
    }

    [Fact] public void MoreThanFifty_IsCancelled()
    {
        var d = PastePolicy.Decide(string.Join("\n", Enumerable.Range(1, 51)));
        Assert.Equal(PasteKind.Cancel, d.Kind);
        Assert.Empty(d.Lines);
        Assert.Equal("pegado cancelado: 51 líneas, máximo 50 · usa un pastebin para textos largos", d.Notice);
    }

    [Fact] public void Empty_InsertsNothing() => Assert.Empty(PastePolicy.Decide("\n\n").Lines);

    [Fact] public async Task Lines_GoOutEvery500ms_ToTheOriginalBuffer()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        var cmd = new CommandProcessor(h.Manager);
        cmd.Paste(h.Buffer("#lobby"), "uno\ndos\ntres");
        Assert.Equal(["PRIVMSG #lobby :uno"], h.Sent);
        h.Manager.Active = h.Buffer("#dev");                               // cambiar de buffer no las desvía
        h.Time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.Single(h.Sent);
        h.Time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("PRIVMSG #lobby :dos", h.Sent[^1]);
        h.Time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(["PRIVMSG #lobby :uno", "PRIVMSG #lobby :dos", "PRIVMSG #lobby :tres"], h.Sent);
    }

    [Fact] public async Task PastedSlashLines_AreText_NotCommands()   // Review Focus 1
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        new CommandProcessor(h.Manager).Paste(h.Buffer("#lobby"), "/quit\n/raw PRIVMSG bob :x");
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["PRIVMSG #lobby :/quit", "PRIVMSG #lobby :/raw PRIVMSG bob :x"], h.Sent);
        Assert.Equal(SessionState.Connected, h.Session.State);
    }

    [Fact] public async Task Cancel_ShowsNoticeAndSendsNothing()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        new CommandProcessor(h.Manager).Paste(h.Buffer("#lobby"), string.Join("\n", Enumerable.Range(1, 70)));
        Assert.Empty(h.Sent);
        Assert.StartsWith("pegado cancelado: 70 líneas, máximo 50", h.Texts(h.Buffer("#lobby"))[^1]);
    }

    [Fact] public async Task Confirm_SendsNothingUntilConfirmed_ThenPaced()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var cmd = new CommandProcessor(h.Manager);
        var lobby = h.Buffer("#lobby");
        int before = lobby.Lines.Count;
        var d = cmd.Paste(lobby, string.Join("\n", Enumerable.Range(1, 7)));
        Assert.Equal(PasteKind.Confirm, d.Kind);
        Assert.Empty(h.Sent);
        Assert.Equal(before, lobby.Lines.Count);                     // no notice: the prompt asks
        cmd.SendPaste(lobby, d.Lines);
        Assert.Equal(["PRIVMSG #lobby :1"], h.Sent);
        h.Time.Advance(PasteQueue.Interval * 6);
        Assert.Equal(Enumerable.Range(1, 7).Select(i => $"PRIVMSG #lobby :{i}"), h.Sent);
    }

    [Fact] public async Task Confirm_WhileDisconnected_SaysWhyAndDoesNotAsk()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var lobby = h.Buffer("#lobby");
        await h.Session.DisconnectAsync();
        var d = new CommandProcessor(h.Manager).Paste(lobby, string.Join("\n", Enumerable.Range(1, 7)));
        Assert.Equal(PasteKind.Cancel, d.Kind);
        Assert.Equal(UiText.NotConnected, lobby.Lines[^1].Text);
    }

    [Fact] public async Task Insert_SendsNothing()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        Assert.Equal(PasteKind.Insert, new CommandProcessor(h.Manager).Paste(h.Buffer("#lobby"), "hola").Kind);
        Assert.Empty(h.Sent);
    }

    [Fact] public async Task Disconnect_DropsTheRest_EvenAfterReconnect()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        new CommandProcessor(h.Manager).Paste(h.Buffer("#lobby"), "uno\ndos\ntres");
        await h.ReconnectAsync();
        h.Receive(":nova!k@h JOIN #lobby");
        h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["PRIVMSG #lobby :uno"], h.Sent.Where(l => l.StartsWith("PRIVMSG", StringComparison.Ordinal)).ToList());
    }

    [Fact] public async Task ClosedOrLeftBuffer_SkipsQuietly()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        var cmd = new CommandProcessor(h.Manager);
        cmd.Paste(h.Buffer("#lobby"), "a\nb\nc");
        cmd.Paste(h.Buffer("#dev"), "x\ny");
        h.Receive(":nova!k@h PART #lobby");                 // left #lobby
        var dev = h.Buffer("#dev");
        h.Session.CloseBuffer(dev);
        var lobbyLines = h.Buffer("#lobby").Lines.Count;
        h.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(["PRIVMSG #lobby :a"], h.Sent.Where(l => l.StartsWith("PRIVMSG", StringComparison.Ordinal)).ToList());
        Assert.Equal(lobbyLines, h.Buffer("#lobby").Lines.Count);
    }

    [Fact] public async Task NoSessionForBuffer_ShowsNotice()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var orphan = new SexyIRC.App.Model.Buffer("x", "#x", BufferKind.Channel);
        new CommandProcessor(h.Manager).Paste(orphan, "a\nb");
        Assert.Equal("no hay una red para este buffer", orphan.Lines[^1].Text);
    }

    [Fact] public async Task WhileDisconnected_ShowsOneNoticeAndSendsNothing()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var lobby = h.Buffer("#lobby");
        await h.Session.DisconnectAsync();
        h.Sent.Clear();
        int before = lobby.Lines.Count;
        new CommandProcessor(h.Manager).Paste(lobby, "a\nb\nc");
        h.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(before + 1, lobby.Lines.Count);
        Assert.Equal(UiText.NotConnected, lobby.Lines[^1].Text);
        Assert.Empty(h.Sent);
    }

    [Fact] public async Task NotJoinedChannel_ShowsOneNoticeAndSendsNothing()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Receive(":nova!k@h PART #lobby");
        var lobby = h.Buffer("#lobby");
        h.Sent.Clear();
        int before = lobby.Lines.Count;
        new CommandProcessor(h.Manager).Paste(lobby, "a\nb\nc");
        h.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(before + 1, lobby.Lines.Count);
        Assert.Equal("no estás en #lobby · /join #lobby para volver", lobby.Lines[^1].Text);
        Assert.Empty(h.Sent);
    }
}
