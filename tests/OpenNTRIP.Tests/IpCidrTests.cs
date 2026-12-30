using System.Net;
using OpenNTRIP.Core.Networking;
using Xunit;

namespace OpenNTRIP.Tests;

public class IpCidrTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7/32")]
    [InlineData("203.0.113.7/24", "203.0.113.0/24")]
    [InlineData(" 203.0.113.7/16 ", "203.0.0.0/16")]
    [InlineData("0.0.0.0/0", "0.0.0.0/0")]
    [InlineData("2001:db8:1234:5678::1", "2001:db8:1234:5678::1/128")]
    [InlineData("2001:db8:1234:5678::1/48", "2001:db8:1234::/48")]
    [InlineData("::ffff:203.0.113.7/32", "203.0.113.7/32")]
    public void Parse_NormalizesPrefix(string input, string expected)
    {
        var cidr = IpCidr.Parse(input);

        Assert.Equal(expected, cidr.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-ip")]
    [InlineData("203.0.113.7/33")]
    [InlineData("203.0.113.7/-1")]
    [InlineData("203.0.113.7/24/8")]
    [InlineData("2001:db8::1/129")]
    public void TryParse_RejectsInvalidInput(string input)
    {
        Assert.False(IpCidr.TryParse(input, out _));
    }

    [Theory]
    [InlineData("203.0.113.7/24", "203.0.113.7", true)]
    [InlineData("203.0.113.0/24", "203.0.113.255", true)]
    [InlineData("203.0.113.0/24", "203.0.114.1", false)]
    [InlineData("2001:db8::/32", "2001:db8:ffff::1", true)]
    [InlineData("2001:db8::/32", "2001:db9::1", false)]
    [InlineData("203.0.113.7/32", "203.0.113.7", true)]
    [InlineData("203.0.113.7/32", "203.0.113.8", false)]
    [InlineData("203.0.113.0/24", "::ffff:203.0.113.7", true)]
    public void Contains_MatchesWithinPrefix(string cidrText, string addressText, bool expected)
    {
        var cidr = IpCidr.Parse(cidrText);
        var address = IPAddress.Parse(addressText);

        Assert.Equal(expected, cidr.Contains(address));
    }

    [Fact]
    public void DefaultSubnet_UsesTwentyFourForIpv4AndFortyEightForIpv6()
    {
        Assert.Equal("203.0.113.0/24", IpCidr.DefaultSubnet(IPAddress.Parse("203.0.113.7")).ToString());
        Assert.Equal("2001:db8:1234::/48", IpCidr.DefaultSubnet(IPAddress.Parse("2001:db8:1234:5678::1")).ToString());
        Assert.Equal("203.0.113.0/24", IpCidr.DefaultSubnet(IPAddress.Parse("::ffff:203.0.113.7")).ToString());
    }

    [Fact]
    public void FromAddress_IsFullLengthPrefix()
    {
        Assert.Equal("203.0.113.7/32", IpCidr.FromAddress(IPAddress.Parse("203.0.113.7")).ToString());
        Assert.Equal("2001:db8::1/128", IpCidr.FromAddress(IPAddress.Parse("2001:db8::1")).ToString());
    }
}
