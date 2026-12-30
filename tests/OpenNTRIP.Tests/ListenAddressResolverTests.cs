using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OpenNTRIP.Core.Networking;
using Xunit;

namespace OpenNTRIP.Tests;

public class ListenAddressResolverTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void Resolve_WildcardSpecifications_ReturnsAny(string? specification)
    {
        var result = ListenAddressResolver.Resolve(specification);

        Assert.True(result.Any);
        Assert.Empty(result.Addresses);
    }

    [Theory]
    [InlineData("192.168.1.10", "192.168.1.10")]
    [InlineData(" 10.0.0.5 ", "10.0.0.5")]
    [InlineData("fd7a:115c:a1e0::1", "fd7a:115c:a1e0::1")]
    public void Resolve_IpAddress_ReturnsThatAddress(string specification, string expected)
    {
        var result = ListenAddressResolver.Resolve(specification);

        Assert.False(result.Any);
        Assert.Equal(new[] { IPAddress.Parse(expected) }, result.Addresses);
    }

    [Fact]
    public void Resolve_ExistingInterface_ReturnsItsAddresses()
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses
                .Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork));
        Assert.NotNull(nic);

        var expected = nic!.GetIPProperties().UnicastAddresses
            .Select(u => u.Address)
            .First(a => a.AddressFamily == AddressFamily.InterNetwork);

        var result = ListenAddressResolver.Resolve(nic.Name);

        Assert.False(result.Any);
        Assert.Contains(expected, result.Addresses);
    }

    [Fact]
    public void Resolve_UnknownInterface_ThrowsWithInterfaceName()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => ListenAddressResolver.Resolve("definitely-not-a-nic0"));

        Assert.Contains("definitely-not-a-nic0", exception.Message);
    }
}
