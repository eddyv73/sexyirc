using SexyIRC.App.Model;
using SexyIRC.Core.Irc;

namespace SexyIRC.Tests;

public class ModeTextTests
{
    [Fact] public void Op_Voice_HalfOp() => Assert.Equal(["alice da op a bob", "alice quita voz a bob", "alice da medio op a carol"],
        ModeText.Channel("alice", [new(true,'o',"bob"), new(false,'v',"bob"), new(true,'h',"carol")]));
    [Fact] public void Ban_And_Flags() => Assert.Equal(["alice pone +b *!*@x", "alice pone modo +nt"],
        ModeText.Channel("alice", [new(true,'n',null), new(true,'b',"*!*@x"), new(true,'t',null)]));
    [Fact] public void Limit() => Assert.Equal(["alice pone +l 50"], ModeText.Channel("alice", [new(true,'l',"50")]));
    [Fact] public void Unban_And_Quiet() => Assert.Equal(["alice pone -b *!*@x", "alice pone +q bob"],
        ModeText.Channel("alice", [new(false,'b',"*!*@x"), new(true,'q',"bob")]));
    [Fact] public void MixedSigns() => Assert.Equal(["alice pone modo +n-s"],
        ModeText.Channel("alice", [new(true,'n',null), new(false,'s',null)]));
    [Fact] public void User() => Assert.Equal("nova pone modo +i", ModeText.User("nova", [new(true,'i',null)]));
}
