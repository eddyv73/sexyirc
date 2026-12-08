using SexyIRC.Core.Bouncer;

namespace SexyIRC.Tests;

public class PasswordHasherTests
{
    [Fact]
    public void Hash_ThenVerify_True()
    {
        var hash = PasswordHasher.Hash("s3cret");
        Assert.StartsWith("pbkdf2-sha256$210000$", hash);
        Assert.True(PasswordHasher.Verify("s3cret", hash));
    }

    [Fact]
    public void Verify_WrongPassword_False() =>
        Assert.False(PasswordHasher.Verify("nope", PasswordHasher.Hash("s3cret")));

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("pbkdf2-sha256$x$y$z")]
    public void Verify_MalformedHash_False(string hash) =>
        Assert.False(PasswordHasher.Verify("s3cret", hash));

    [Fact]
    public void Hash_IsSaltedDifferentEachTime() =>
        Assert.NotEqual(PasswordHasher.Hash("s3cret"), PasswordHasher.Hash("s3cret"));
}
