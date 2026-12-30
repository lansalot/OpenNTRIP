using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OpenNTRIP.Core.Networking;

/// <summary>
/// Resolved listen addresses for a server endpoint. <see cref="Any"/> means every address
/// (dual-stack wildcard). Otherwise <see cref="Addresses"/> holds one address per NIC address.
/// </summary>
public sealed record ListenAddresses(bool Any, IReadOnlyList<IPAddress> Addresses);

/// <summary>
/// Parses a bind specification: empty/<c>*/</c> or a wildcard literal (all interfaces), an IP address,
/// or a network interface name (e.g. <c>enp0s6</c>, <c>tailscale0</c>). Interface names resolve to every
/// unicast address currently assigned to that interface.
/// </summary>
public static class ListenAddressResolver
{
    public const string Wildcard = "*";

    public static ListenAddresses Resolve(string? specification)
    {
        var value = specification?.Trim();
        if (string.IsNullOrEmpty(value) || value == Wildcard)
        {
            return new ListenAddresses(true, Array.Empty<IPAddress>());
        }

        if (IPAddress.TryParse(value, out var parsed))
        {
            if (parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.IPv6Any))
            {
                return new ListenAddresses(true, Array.Empty<IPAddress>());
            }

            return new ListenAddresses(false, new[] { parsed });
        }

        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var match = interfaces.FirstOrDefault(nic => string.Equals(nic.Name, value, StringComparison.Ordinal));
        if (match is null)
        {
            var names = string.Join(", ", interfaces.Select(nic => nic.Name));
            throw new InvalidOperationException(
                $"No network interface named '{value}'. Available interfaces: {names}.");
        }

        var properties = match.GetIPProperties();
        var addresses = properties.UnicastAddresses
            .Select(unicast => unicast.Address)
            .Select(address => address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6LinkLocal
                ? new IPAddress(address.GetAddressBytes(), properties.GetIPv6Properties().Index)
                : address)
            .Distinct()
            .ToArray();

        if (addresses.Length == 0)
        {
            throw new InvalidOperationException($"Network interface '{value}' has no IP addresses assigned.");
        }

        return new ListenAddresses(false, addresses);
    }
}
