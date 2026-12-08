using System.Net;
using SexyIRC.App.Model.Dcc;

namespace SexyIRC.Tests;

public class DccAddressTests
{
    [Fact] public void Parse_And_Format()
    {
        Assert.Equal(IPAddress.Loopback, DccAddress.Parse("2130706433"));
        Assert.Equal(IPAddress.Parse("192.0.2.1"), DccAddress.Parse("3221225985"));
        Assert.Equal(IPAddress.Parse("192.0.2.1"), DccAddress.Parse("192.0.2.1"));
        Assert.Equal(IPAddress.Parse("2001:db8::1"), DccAddress.Parse("2001:db8::1"));
        Assert.Null(DccAddress.Parse("4294967296"));
        Assert.Equal("3221225985", DccAddress.Format(IPAddress.Parse("192.0.2.1")));
    }

    [Fact] public void Parse_MappedAndEdgeCases()
    {
        Assert.Equal(IPAddress.Parse("::ffff:127.0.0.1"), DccAddress.Parse("::ffff:127.0.0.1"));
        Assert.Equal(IPAddress.Any, DccAddress.Parse("0"));
        Assert.Equal(IPAddress.Broadcast, DccAddress.Parse("4294967295"));
        Assert.Equal("2001:db8::1", DccAddress.Format(IPAddress.Parse("2001:db8::1")));
        Assert.Equal("2130706433", DccAddress.Format(IPAddress.Parse("::ffff:127.0.0.1")));
    }

    [Theory]
    [InlineData("")] [InlineData(" ")] [InlineData("x")] [InlineData("-1")] [InlineData("+5")]
    [InlineData("99999999999999999999999")] [InlineData("0x7f000001")] [InlineData("127.1")]
    [InlineData("127.0.0.256")] [InlineData("127.0.0.1.")] [InlineData("1.2.3.4.5")] [InlineData("010.0.0.1")]
    [InlineData("fe80::1%eth0")] [InlineData("[::1]")] [InlineData("::g")] [InlineData("homelab.example")]
    public void Parse_Invalid(string field) => Assert.Null(DccAddress.Parse(field));

    [Fact] public void Parse_TooLong() => Assert.Null(DccAddress.Parse(new string('1', 1000)));

    [Theory]
    [InlineData("192.0.2.1", 5000, false, true)]
    [InlineData("127.0.0.1", 5000, false, false)]
    [InlineData("127.0.0.1", 5000, true, true)]
    [InlineData("127.5.5.5", 5000, false, false)]
    [InlineData("0.0.0.0", 5000, true, false)]
    [InlineData("224.0.0.1", 5000, false, false)]
    [InlineData("239.255.255.250", 5000, false, false)]
    [InlineData("255.255.255.255", 5000, false, false)]
    [InlineData("192.0.2.1", 80, false, false)]
    [InlineData("192.0.2.1", 0, false, false)]
    [InlineData("192.0.2.1", 1023, false, false)]
    [InlineData("192.0.2.1", 1024, false, true)]
    [InlineData("192.0.2.1", 65535, false, true)]
    [InlineData("192.0.2.1", 65536, false, false)]
    [InlineData("::ffff:127.0.0.1", 5000, false, false)]   // IPv4 mapeada
    [InlineData("::ffff:127.0.0.1", 5000, true, true)]
    [InlineData("::ffff:169.254.1.1", 5000, true, false)]
    [InlineData("::1", 5000, false, false)]
    [InlineData("::1", 5000, true, true)]
    [InlineData("::", 5000, true, false)]
    [InlineData("169.254.10.1", 5000, true, false)]       // link-local, incluso con allowLoopback
    [InlineData("fe80::1", 5000, true, false)]
    [InlineData("febf::1", 5000, true, false)]
    [InlineData("ff02::1", 5000, true, false)]
    [InlineData("2001:db8::1", 5000, false, true)]
    [InlineData("0.1.2.3", 5000, true, false)]            // 0.0.0.0/8
    [InlineData("::192.0.2.1", 5000, true, false)]        // ::/96 compatible con IPv4
    [InlineData("::127.0.0.1", 5000, true, false)]
    [InlineData("::ffff:0:192.0.2.1", 5000, true, false)] // ::ffff:0:0/96 (SIIT)
    [InlineData("fec0::1", 5000, true, false)]            // site-local
    [InlineData("feff::1", 5000, true, false)]
    [InlineData("::ffff:0.1.2.3", 5000, true, false)]
    [InlineData("192.168.1.20", 5000, false, true)]       // LAN permitida
    [InlineData("10.0.0.5", 5000, false, true)]
    [InlineData("172.16.0.5", 5000, false, true)]
    public void IsAcceptablePeer(string ip, int port, bool allowLoopback, bool expected) =>
        Assert.Equal(expected, DccAddress.IsAcceptablePeer(IPAddress.Parse(ip), port, allowLoopback));

    [Fact] public void Choose_Order()
    {
        IPAddress? Gw() => IPAddress.Parse("192.0.2.7");
        Assert.Equal(IPAddress.Parse("192.0.2.9"), DccAddress.Choose("192.0.2.9", IPAddress.Parse("192.0.2.5"), Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.5"), DccAddress.Choose("", IPAddress.Parse("192.0.2.5"), Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.5"), DccAddress.Choose(null, IPAddress.Parse("192.0.2.5"), Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.5"), DccAddress.Choose("no es ip", IPAddress.Parse("192.0.2.5"), Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.7"), DccAddress.Choose("", IPAddress.Loopback, Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.7"), DccAddress.Choose("", IPAddress.Any, Gw));
        Assert.Equal(IPAddress.Parse("192.0.2.7"), DccAddress.Choose("", IPAddress.IPv6Loopback, Gw));
        Assert.Null(DccAddress.Choose("", null, () => null));
    }

    [Fact] public void Choose_DoesNotCallTheGateway_WhenNotNeeded()
    {
        int calls = 0;
        DccAddress.Choose("192.0.2.9", null, () => { calls++; return null; });
        DccAddress.Choose("", IPAddress.Parse("192.0.2.5"), () => { calls++; return null; });
        Assert.Equal(0, calls);
    }

    [Fact] public void TryParseConfigured_RefusesLoopbackAndMulticast()
    {
        Assert.True(DccAddress.TryParseConfigured("192.0.2.9", out var ip));
        Assert.Equal(IPAddress.Parse("192.0.2.9"), ip);
        Assert.True(DccAddress.TryParseConfigured(" 2001:db8::1 ", out ip));
        Assert.Equal(IPAddress.Parse("2001:db8::1"), ip);
        foreach (var bad in new[] { "127.0.0.1", "::1", "0.0.0.0", "::", "224.0.0.1", "ff02::1", "255.255.255.255", "::ffff:127.0.0.1", "", "x", "3221225985" })
            Assert.False(DccAddress.TryParseConfigured(bad, out _), bad);
    }

    [Fact] public void Ack_Over4GB()
    {
        Assert.Equal(new byte[] { 0x2A, 0x05, 0xF2, 0x00 }, DccAck.Encode(5_000_000_000));
        Assert.True(DccAck.Completes(0x2A05F200u, 5_000_000_000));
        Assert.False(DccAck.Completes(1000u, 5_000_000_000));
    }

    [Fact] public void Ack_Small()
    {
        Assert.Equal(new byte[] { 0, 0, 0x04, 0xD2 }, DccAck.Encode(1234));
        Assert.True(DccAck.Completes(1234u, 1234));
    }

    [Theory][InlineData(5, "5 B")][InlineData(1000, "1000 B")][InlineData(1234, "1.2 KB")][InlineData(5_000_000_000, "4.7 GB")]
    [InlineData(0, "0 B")][InlineData(1023, "1023 B")][InlineData(1024, "1.0 KB")][InlineData(3_145_728, "3.0 MB")]
    public void Size(long bytes, string text) => Assert.Equal(text, DccText.Size(bytes));
}
