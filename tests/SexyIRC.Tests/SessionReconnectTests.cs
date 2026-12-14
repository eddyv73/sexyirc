using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>Rejoin after a drop or a restart, OpenChannels, registration lines, dead connections and connect commands.</summary>
public class SessionReconnectTests
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

    // The connection drops; the reconnect (after 1 s) registers as nova.
    private static void DropAndReconnect(SessionHarness h, string reason = "Connection closed by server.")
    {
        h.Client.SimulateDisconnect(reason);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        h.Receive(":srv 001 nova :Welcome");
    }

    private static List<string> Joins(SessionHarness h) => h.Sent.Where(l => l.StartsWith("JOIN", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task Drop_TellsEveryJoinedChannel_AndRejoinsThem()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Receive(":nova!u@h PART #dev");
        h.Sent.Clear();

        h.Client.SimulateDisconnect("Connection closed by server.");
        Assert.Equal("conexión perdida · reconectando…", h.Buffer("#lobby").Lines[^1].Text);
        Assert.DoesNotContain(h.Buffer("#dev").Lines, l => l.Text.StartsWith("conexión perdida", StringComparison.Ordinal));

        h.Time.Advance(TimeSpan.FromSeconds(1));
        h.Receive(":srv 001 nova :Welcome");
        Assert.Equal(["JOIN #lobby"], Joins(h));

        h.Receive(":nova!u@h JOIN #lobby");
        Assert.True(h.Buffer("#lobby").IsJoined);
        Assert.Equal("de vuelta en #lobby", h.Buffer("#lobby").Lines[^1].Text);
    }

    [Fact]
    public async Task Drop_FailedRetries_StillRejoinOnce()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Client.SimulateDisconnect("Connection closed by server.");
        h.Time.Advance(TimeSpan.FromSeconds(1));
        h.Client.SimulateDisconnect("Connection refused");          // the first retry fails
        h.Time.Advance(TimeSpan.FromSeconds(2));
        h.Receive(":srv 001 nova :Welcome");
        Assert.Equal(["JOIN #lobby"], Joins(h));
        Assert.Single(h.Buffer("#lobby").Lines, l => l.Text.StartsWith("conexión perdida", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rejoin_DoesNotRepeatAutojoin_AndUsesKeys()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.Autojoin = "#auto";
        h.Session.SendRaw("JOIN #secreto clave");
        h.Receive(":nova!u@h JOIN #auto");
        h.Receive(":nova!u@h JOIN #secreto");
        h.Receive(":nova!u@h JOIN #lobby");
        h.Sent.Clear();

        DropAndReconnect(h);
        Assert.Equal(["JOIN #auto", "JOIN #secreto,#lobby clave"], Joins(h));
    }

    [Fact]
    public async Task OpenChannels_FollowOwnJoinsAndParts_AndAreSavedOnce()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.SendRaw("JOIN #k clave");
        h.Receive(":nova!u@h JOIN #a");
        h.Receive(":nova!u@h JOIN #k");
        h.Receive(":bob!u@h JOIN #a");                               // someone else's join changes nothing
        Assert.Equal(["#a", "#k:clave"], h.Session.Entry.OpenChannels);
        Assert.Equal(0, h.Saves);
        h.Time.Advance(SaveDelay);
        Assert.Equal(1, h.Saves);

        h.Receive(":nova!u@h PART #a :bye");
        Assert.Equal(["#k:clave"], h.Session.Entry.OpenChannels);
        h.Time.Advance(SaveDelay);
        Assert.Equal(2, h.Saves);
    }

    [Fact]
    public async Task Kick_IsNeverRejoined()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Receive(":op!u@h KICK #dev nova :fuera");
        Assert.Equal(["#lobby"], h.Session.Entry.OpenChannels);
        h.Sent.Clear();
        DropAndReconnect(h);
        Assert.Equal(["JOIN #lobby"], Joins(h));
    }

    [Fact]
    public async Task Close_ForgetsTheChannel()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        h.Manager.Close(h.Buffer("#dev"));
        Assert.Equal(["#lobby"], h.Session.Entry.OpenChannels);
        // Closed while out of it (no PART sent): forgotten all the same.
        h.Receive(":op!u@h KICK #lobby nova");
        h.Session.Entry.OpenChannels.Add("#lobby");
        h.Manager.Close(h.Buffer("#lobby"));
        Assert.Empty(h.Session.Entry.OpenChannels);
    }

    [Fact]
    public async Task Restart_JoinsOpenChannels_WithTheirKeys()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.Autojoin = "#a";
        h.Session.Entry.OpenChannels = ["#A", "#k:clave", "#b"];
        await h.ReconnectAsync();          // as a new start: nothing was joined on this connection
        Assert.Equal(["JOIN #a", "JOIN #k,#b clave"], Joins(h));
    }

    [Fact]
    public async Task ManualDisconnect_KeepsOpenChannels_AndSavesThem()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby");
        await h.Manager.DisconnectAsync(h.Session);
        Assert.Equal(["#lobby"], h.Session.Entry.OpenChannels);
        Assert.DoesNotContain(h.Buffer("#lobby").Lines, l => l.Text.StartsWith("conexión perdida", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThroughABouncer_NothingIsRejoinedByTheApp_ButTheReturnIsSaid()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Session.Entry.ViaBouncer = true;
        h.Session.Entry.BouncerHost = "bnc.example";
        h.Session.Entry.BouncerFingerprint = "AA";
        h.Sent.Clear();
        DropAndReconnect(h);
        Assert.Empty(Joins(h));
        h.Receive(":nova!u@h JOIN #lobby");                         // the bouncer's burst
        Assert.Equal("de vuelta en #lobby", h.Buffer("#lobby").Lines[^1].Text);
    }

    [Fact]
    public async Task NickTaken_SaysWhichNickWasUsed()
    {
        using var h = await SessionHarness.ConnectedAsync();
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv 433 * nova :Nickname is already in use");
        Assert.Contains("NICK nova_", h.Sent);
        h.Receive(":srv 001 nova_ :Welcome");
        Assert.Contains("nova está en uso; conectado como nova_ · /nick para cambiarlo", h.Texts(h.Session.ServerBuffer));
        Assert.Equal("nova_", h.Session.Nick);
    }

    [Fact]
    public async Task NickTaken_UsesTheAlternativeNick()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.AltNick = "pepa";
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv 433 * nova :Nickname is already in use");
        Assert.Equal("NICK pepa", h.Sent[^1]);
    }

    [Fact]
    public async Task InvalidNick_StopsWithAMessage_AndNoRetry()
    {
        using var h = await SessionHarness.ConnectedAsync();
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv 432 * nova :Erroneous Nickname");
        Assert.Contains("nick no válido: nova (Erroneous Nickname) · cámbialo en ⋯ → editar", h.Texts(h.Session.ServerBuffer));
        Assert.False(h.Session.RetryPending);
        Assert.Equal(SessionState.Disconnected, h.Session.State);
    }

    [Fact]
    public async Task Welcome_IsShown_MyInfoIsNot()
    {
        using var h = await SessionHarness.ConnectedAsync();
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv 001 nova :Bienvenido a PruebaNet, nova");
        h.Receive(":srv 004 nova srv miniircd-1.0 io ntklovb");
        var texts = h.Texts(h.Session.ServerBuffer);
        Assert.Contains("Bienvenido a PruebaNet, nova", texts);
        Assert.DoesNotContain(texts, t => t.Contains("ntklovb"));
    }

    [Fact]
    public async Task DeadConnection_IsADrop_AndReconnects()
    {
        using var h = await SessionHarness.ConnectedAsync("#lobby");
        var first = h.Client;
        // Lag pings every 30 s; nothing comes back.
        h.Time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(SessionState.Connected, h.Session.State);
        Assert.Contains(h.Sent, l => l.StartsWith("PING", StringComparison.Ordinal));
        h.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.NotEqual(SessionState.Connected, h.Session.State);
        Assert.Contains("el servidor dejó de responder", h.Texts(h.Session.ServerBuffer));
        Assert.Equal("conexión perdida · reconectando…", h.Buffer("#lobby").Lines[^1].Text);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotSame(first, h.Client);
    }

    [Fact]
    public async Task LiveConnection_IsNotDropped()
    {
        using var h = await SessionHarness.ConnectedAsync();
        for (int i = 0; i < 6; i++)
        {
            h.Time.Advance(TimeSpan.FromSeconds(30));
            h.Receive(":srv PONG srv :x");
        }
        Assert.Equal(SessionState.Connected, h.Session.State);
    }

    [Fact]
    public async Task RegistrationTimeout_IsADrop_AndRetries()
    {
        using var h = await SessionHarness.ConnectedAsync();
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Time.Advance(TimeSpan.FromSeconds(60));
        Assert.Contains(h.Texts(h.Session.ServerBuffer), t => t.StartsWith("el servidor no completó el registro a tiempo", StringComparison.Ordinal));
        Assert.True(h.Session.RetryPending);
    }

    [Fact]
    public async Task ServerError_GoesIntoTheDropLine_Once()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Receive("ERROR :Closing Link: ping timeout");
        h.Client.SimulateDisconnect("Connection closed by server.");
        var texts = h.Texts(h.Session.ServerBuffer);
        Assert.Contains("el servidor cerró la conexión (Closing Link: ping timeout)", texts);
        Assert.DoesNotContain("Closing Link: ping timeout", texts);
    }

    [Fact]
    public async Task BouncerLoginFailure_SaidOnce_AndNotRetried()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.ViaBouncer = true;
        h.Session.Entry.BouncerHost = "bnc.example";
        h.Session.Entry.BouncerUser = "nova/homelab";
        h.Session.Entry.BouncerPassword = "mal";
        h.Session.Entry.BouncerFingerprint = "AA";
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":bnc CAP * LS :sasl");
        h.Receive(":bnc CAP * ACK :sasl");
        h.Receive("AUTHENTICATE +");
        h.Receive(":bnc 904 * :SASL authentication failed");
        h.Receive("ERROR :Invalid credentials");
        h.Client.SimulateDisconnect("Connection closed by server.");
        var texts = h.Texts(h.Session.ServerBuffer);
        Assert.Single(texts, t => t == ConnectionErrorText.BouncerCredentials);
        Assert.DoesNotContain("Invalid credentials", texts);
        Assert.False(h.Session.RetryPending);
        Assert.Equal(ConnectionErrorText.BouncerCredentials, h.Session.StateDetail);
    }

    [Fact]
    public async Task SaslFailure_Direct_IsSaidInSpanish()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.UseSasl = true;
        h.Session.Entry.SaslAccount = "nova";
        h.Session.Entry.SaslPassword = "mal";
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv CAP * LS :sasl");
        h.Receive(":srv CAP * ACK :sasl");
        h.Receive(":srv 904 * :SASL authentication failed");
        Assert.Contains(h.Texts(h.Session.ServerBuffer), t => t.StartsWith("SASL: cuenta o contraseña incorrectas", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaslNotOffered_IsSaid()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.UseSasl = true;
        h.Session.Entry.SaslAccount = "nova";
        h.Session.Entry.SaslPassword = "pw";
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Receive(":srv CAP * LS :multi-prefix");
        Assert.Contains(h.Texts(h.Session.ServerBuffer), t => t.StartsWith("este servidor no ofrece SASL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConnectCommands_RunInOrder_ServicesQuietly()
    {
        using var h = await SessionHarness.ConnectedAsync();
        h.Session.Entry.ConnectCommands = ["/msg NickServ IDENTIFY secreto", "  ", "/mode nova +x", "/quote PRIVMSG ChanServ :INVITE #x"];
        var raised = new List<string>();
        h.Session.ConnectCommandDue += (_, c) => raised.Add(c);
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Sent.Clear();
        h.Receive(":srv 001 nova :Welcome");

        Assert.Equal(["/mode nova +x"], raised);
        Assert.Contains("PRIVMSG NickServ :IDENTIFY secreto", h.Sent);
        Assert.Contains("PRIVMSG ChanServ :INVITE #x", h.Sent);
        Assert.DoesNotContain(h.Session.Buffers, b => b.Name == "NickServ");
        var texts = h.Texts(h.Session.ServerBuffer);
        Assert.Contains("comando de conexión enviado a NickServ", texts);
        Assert.DoesNotContain(texts, t => t.Contains("secreto"));

        // The server's echo (echo-message) of the services line is not shown either.
        h.Receive(":nova!u@h PRIVMSG NickServ :IDENTIFY secreto");
        Assert.DoesNotContain(h.Session.Buffers, b => b.Name == "NickServ");
    }

    [Fact]
    public async Task ConnectCommands_ThroughTheCommandProcessor()
    {
        using var h = await SessionHarness.ConnectedAsync();
        var commands = new CommandProcessor(h.Manager);
        h.Session.ConnectCommandDue += (_, c) => commands.Execute(h.Session.ServerBuffer, c);
        h.Session.Entry.ConnectCommands = ["/join #extra", "/mode nova +i"];
        await h.Session.DisconnectAsync();
        await h.Session.ConnectAsync();
        h.Sent.Clear();
        h.Receive(":srv 001 nova :Welcome");
        Assert.Equal(["JOIN #extra", "MODE nova +i"], h.Sent.Where(l => l.StartsWith("JOIN") || l.StartsWith("MODE")));
    }
}
