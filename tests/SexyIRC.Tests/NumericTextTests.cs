using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class NumericTextTests
{
    private static IrcMessage P(string line) => IrcMessageParser.Parse(line);

    [Fact] public void Banned() => Assert.Equal("#lobby: no puedes entrar (estás baneado)", NumericText.Error(P(":srv 474 nova #lobby :Cannot join channel (+b)")));
    [Fact] public void NotOnChannel441() => Assert.Equal("bob no está en #lobby", NumericText.Error(P(":srv 441 nova bob #lobby :They aren't on that channel")));
    [Fact] public void NoPrivileges() => Assert.Equal("no tienes privilegios de operador de IRC", NumericText.Error(P(":srv 481 nova :Permission Denied")));
    [Fact] public void UnknownError_UsesServerText() => Assert.Equal("x: Weird", NumericText.Error(P(":srv 499 nova x :Weird")));
    [Fact] public void UnknownError_WithoutMiddle_OnlyText() => Assert.Equal("Weird", NumericText.Error(P(":srv 499 nova :Weird")));
    [Fact] public void Generic_DropsTarget() => Assert.Equal("There are 3 users", NumericText.Generic(P(":srv 251 nova :There are 3 users")));
    [Fact] public void Generic_JoinsParameters() => Assert.Equal("a b c", NumericText.Generic(P(":srv 252 nova a b :c")));

    [Theory]
    [InlineData(399, false)]
    [InlineData(400, true)]
    [InlineData(599, true)]
    [InlineData(600, false)]
    public void IsError_Range(int code, bool expected) => Assert.Equal(expected, NumericText.IsError(code));
}
