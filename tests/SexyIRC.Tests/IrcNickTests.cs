using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class IrcNickTests
{
    [Theory]
    [InlineData("nova")]
    [InlineData("Nova_[away]")]
    [InlineData("a-b^c|d`e{f}g\\h")]
    public void Valid(string nick) => Assert.True(IrcNick.IsValid(nick));

    [Theory]
    [InlineData("", "escribe un nick")]
    [InlineData("   ", "escribe un nick")]
    [InlineData("dos palabras", "sin espacios")]
    [InlineData("1nova", "no puede empezar por un número ni por -")]
    [InlineData("-nova", "no puede empezar por un número ni por -")]
    public void Invalid(string nick, string problem) => Assert.Equal(problem, IrcNick.Problem(nick));

    [Fact]
    public void Accents_AndLength_AreRefused()
    {
        Assert.StartsWith("el carácter «ñ»", IrcNick.Problem("peña"));
        Assert.Equal("máximo 30 caracteres", IrcNick.Problem(new string('a', 31)));
    }
}
