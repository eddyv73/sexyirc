using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class IrcClientRegistrationTests
{
    private readonly List<string> sent = [];
    private readonly List<ConnectionStateEventArgs> states = [];
    private readonly List<IrcProblemEventArgs> problems = [];
    private readonly List<string> notices = [];
    private readonly ManualTimeProvider time = new();

    private IrcClient Create(string? altNick = null, string? sasl = null, string[]? autojoin = null,
        TimeSpan? registration = null)
    {
        var c = new IrcClient(new IrcConnectionOptions
        {
            Host = "irc.example.org",
            Nick = "nova",
            AltNick = altNick,
            SaslAccount = sasl,
            SaslPassword = sasl is null ? null : "secreto",
            AutoJoinChannels = autojoin ?? [],
            RegistrationTimeout = registration ?? IrcConnectionOptions.DefaultRegistrationTimeout,
        }, sent.Add, time);
        c.StateChanged += (_, e) => states.Add(e);
        c.Problem += (_, e) => problems.Add(e);
        c.ServerNotice += (_, e) => notices.Add(e.Text);
        c.StartRegistration();
        return c;
    }

    [Fact]
    public void NickInUse_TriesTheAlternativeFirst_ThenUnderscores()
    {
        var c = Create(altNick: "pepe");
        c.Receive(":srv 433 * nova :in use");
        Assert.Equal("NICK pepe", sent[^1]);
        c.Receive(":srv 433 * pepe :in use");
        Assert.Equal("NICK pepe_", sent[^1]);
        c.Receive(":srv 001 pepe_ :Welcome");
        Assert.Equal("pepe_", c.Nick);
        Assert.Equal("nova", c.RejectedNick);
    }

    [Fact]
    public void NickInUse_WithoutAlternative_AppendsUnderscore()
    {
        var c = Create();
        c.Receive(":srv 433 * nova :in use");
        Assert.Equal("NICK nova_", sent[^1]);
        c.Receive(":srv 001 nova_ :Welcome");
        Assert.Equal("nova", c.RejectedNick);
    }

    [Fact]
    public void NickInUse_ServerThatCutsNicks_StaysWithinItsLength()
    {
        var c = new IrcClient(new IrcConnectionOptions { Host = "h", Nick = "abcdefghij" }, sent.Add, time);
        c.StartRegistration();
        // The server cut "abcdefghij" to 9 characters and says that one is taken.
        c.Receive(":srv 433 * abcdefghi :in use");
        Assert.Equal("NICK abcdefgh_", sent[^1]);
        c.Receive(":srv 433 * abcdefgh_ :in use");
        Assert.Equal("NICK abcdefgh1", sent[^1]);
    }

    [Fact]
    public void FirstNickAccepted_NoRejectedNick()
    {
        var c = Create();
        c.Receive(":srv 001 nova :Welcome");
        Assert.Null(c.RejectedNick);
    }

    [Fact]
    public void ErroneousNick_EndsTheConnection_WithTheReason()
    {
        var c = Create();
        c.Receive(":srv 432 * nová :Erroneous Nickname");
        var last = states[^1];
        Assert.Equal(ConnectionState.Disconnected, last.State);
        var error = Assert.IsType<IrcRegistrationException>(last.Error);
        Assert.Equal(IrcRegistrationFailure.ErroneousNick, error.Failure);
        Assert.Equal("nová", error.Nick);
        Assert.Equal("Erroneous Nickname", error.Message);
    }

    [Fact]
    public void ErroneousNick_AfterWelcome_IsAnOrdinaryNumeric()
    {
        var c = Create();
        NumericEventArgs? numeric = null;
        c.NumericReply += (_, e) => numeric = e;
        c.Receive(":srv 001 nova :Welcome");
        c.Receive(":srv 432 nova n@ :Erroneous Nickname");
        Assert.Equal(432, numeric?.Code);
        Assert.Equal(ConnectionState.Registered, c.State);
    }

    [Fact]
    public void NoWelcome_WithinTheLimit_EndsTheConnection()
    {
        var c = Create(registration: TimeSpan.FromSeconds(60));
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(ConnectionState.Registering, c.State);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ConnectionState.Disconnected, c.State);
        var error = Assert.IsType<IrcRegistrationException>(states[^1].Error);
        Assert.Equal(IrcRegistrationFailure.Timeout, error.Failure);
    }

    [Fact]
    public void Welcome_StopsTheRegistrationLimit()
    {
        var c = Create(registration: TimeSpan.FromSeconds(60));
        c.Receive(":srv 001 nova :Welcome");
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(ConnectionState.Registered, c.State);
    }

    [Fact]
    public void Abort_ReportsADropWithTheError_Once()
    {
        var c = Create();
        c.Receive(":srv 001 nova :Welcome");
        var error = new IrcRegistrationException(IrcRegistrationFailure.NoResponse, "silence");
        c.Abort(error);
        c.Abort(error);
        Assert.Single(states, s => s.State == ConnectionState.Disconnected);
        Assert.Same(error, states[^1].Error);
        Assert.Equal("silence", states[^1].Detail);
    }

    [Fact]
    public void LastReceived_MovesWithEveryLine()
    {
        var c = Create();
        var start = c.LastReceived;
        time.Advance(TimeSpan.FromSeconds(10));
        c.Receive(":srv NOTICE * :hola");
        Assert.Equal(start + TimeSpan.FromSeconds(10), c.LastReceived);
    }

    [Fact]
    public void Welcome_TextIsShown_MyInfoIsNot()
    {
        var c = Create();
        c.Receive(":srv 001 nova :Bienvenido a PruebaNet, nova");
        c.Receive(":srv 004 nova srv miniircd-1.0 io ntklovb");
        Assert.Contains("Bienvenido a PruebaNet, nova", notices);
        Assert.DoesNotContain(notices, n => n.Contains("ntklovb"));
    }

    [Fact]
    public void ServerError_IsKept()
    {
        var c = Create();
        c.Receive("ERROR :Invalid credentials");
        Assert.Equal("Invalid credentials", c.LastServerError);
        Assert.Contains("Invalid credentials", notices);
    }

    [Fact]
    public void Sasl_Failure_IsAProblem_WithItsCode()
    {
        var c = Create(sasl: "nova");
        c.Receive(":srv CAP * LS :sasl");
        c.Receive(":srv CAP * ACK :sasl");
        c.Receive("AUTHENTICATE +");
        c.Receive(":srv 904 * :SASL authentication failed");
        var p = Assert.Single(problems);
        Assert.Equal(IrcProblem.SaslFailed, p.Kind);
        Assert.Equal(904, p.Code);
        Assert.Contains("CAP END", sent);
        c.Receive(":srv 001 nova :Welcome");
        Assert.Single(problems);
    }

    [Fact]
    public void Sasl_NotOffered_IsAProblem()
    {
        var c = Create(sasl: "nova");
        c.Receive(":srv CAP * LS :multi-prefix");
        Assert.Equal(IrcProblem.SaslNotOffered, Assert.Single(problems).Kind);
        c.Receive(":srv 001 nova :Welcome");
        Assert.Single(problems);
    }

    [Fact]
    public void Sasl_ServerWithoutCap_IsAProblemAtTheWelcome()
    {
        var c = Create(sasl: "nova");
        c.Receive(":srv 001 nova :Welcome");
        Assert.Equal(IrcProblem.SaslNotOffered, Assert.Single(problems).Kind);
    }

    [Fact]
    public void Sasl_Success_NoProblem()
    {
        var c = Create(sasl: "nova");
        c.Receive(":srv CAP * LS :sasl");
        c.Receive(":srv CAP * ACK :sasl");
        c.Receive(":srv 903 nova :SASL authentication successful");
        c.Receive(":srv 001 nova :Welcome");
        Assert.Empty(problems);
    }

    [Fact]
    public void WithoutSasl_NoProblem()
    {
        var c = Create();
        c.Receive(":srv CAP * LS :multi-prefix");
        c.Receive(":srv 001 nova :Welcome");
        Assert.Empty(problems);
    }

    [Fact]
    public void Autojoin_KeyedChannelsGoFirst_InOneLine()
    {
        var c = Create(autojoin: ["#a", "#b:clave", "#A", "#c"]);
        c.Receive(":srv 001 nova :Welcome");
        Assert.Equal(["JOIN #b,#a,#c clave"], sent.Where(l => l.StartsWith("JOIN", StringComparison.Ordinal)));
    }
}
