using SexyIRC.Bouncer.Downstream;

namespace SexyIRC.Tests;

public class UserIdentityTests
{
    [Theory]
    [InlineData("nova/homelab@laptop", "nova", "homelab", "laptop")]
    [InlineData("nova/homelab", "nova", "homelab", "default")]
    public void TryParse_Valid(string value, string user, string network, string client)
    {
        Assert.True(UserIdentity.TryParse(value, out var id));
        Assert.Equal(new UserIdentity(user, network, client), id);
    }

    [Theory]
    [InlineData("nova")]
    [InlineData("/homelab")]
    [InlineData("nova/")]
    [InlineData("nova/homelab@")]
    [InlineData("nova/@laptop")]
    [InlineData("")]
    public void TryParse_Invalid(string value)
    {
        Assert.False(UserIdentity.TryParse(value, out _));
    }
}
