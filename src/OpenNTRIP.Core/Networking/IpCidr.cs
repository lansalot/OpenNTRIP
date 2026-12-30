using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace OpenNTRIP.Core.Networking;

/// <summary>
/// An IPv4 or IPv6 address prefix. IPv4-mapped IPv6 addresses are normalised to IPv4 so a block
/// entry for 1.2.3.4 matches connections accepted on a dual-stack socket as ::ffff:1.2.3.4.
/// </summary>
public readonly struct IpCidr : IEquatable<IpCidr>
{
    private readonly byte[] _network;
    private readonly int _prefixLength;

    private IpCidr(byte[] network, int prefixLength)
    {
        _network = network;
        _prefixLength = prefixLength;
    }

    public int PrefixLength => _prefixLength;

    public IPAddress Network => new(_network);

    public int AddressByteCount => _network.Length;

    /// <summary>Normalises an address for storage and matching: IPv4-mapped IPv6 becomes IPv4 and IPv6 scope IDs are dropped.</summary>
    public static IPAddress Normalize(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return new IPAddress(address.GetAddressBytes());
        }

        return address;
    }

    /// <summary>Parses either a bare address (full-length prefix) or an address/prefix-length CIDR.</summary>
    public static bool TryParse(string? text, out IpCidr cidr)
    {
        cidr = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        var slash = value.IndexOf('/');
        var addressText = value;
        int? requestedPrefix = null;
        if (slash >= 0)
        {
            if (value.IndexOf('/', slash + 1) >= 0)
            {
                return false;
            }

            addressText = value[..slash].Trim();
            if (!int.TryParse(value[(slash + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPrefix))
            {
                return false;
            }

            requestedPrefix = parsedPrefix;
        }

        if (!IPAddress.TryParse(addressText, out var address))
        {
            return false;
        }

        address = Normalize(address);
        var bytes = address.GetAddressBytes();
        var maxPrefix = bytes.Length * 8;
        var prefixLength = requestedPrefix ?? maxPrefix;
        if (prefixLength < 0 || prefixLength > maxPrefix)
        {
            return false;
        }

        cidr = new IpCidr(Mask(bytes, prefixLength), prefixLength);
        return true;
    }

    public static IpCidr Parse(string text) =>
        TryParse(text, out var cidr)
            ? cidr
            : throw new FormatException($"'{text}' is not a valid IP address or CIDR prefix.");

    public static IpCidr FromAddress(IPAddress address)
    {
        var bytes = Normalize(address).GetAddressBytes();
        return new IpCidr(bytes, bytes.Length * 8);
    }

    /// <summary>Coarse subnet used when no ASN/announced prefix is available: /24 for IPv4 and /48 for IPv6.</summary>
    public static IpCidr DefaultSubnet(IPAddress address)
    {
        var normalized = Normalize(address);
        var bytes = normalized.GetAddressBytes();
        var prefixLength = normalized.AddressFamily == AddressFamily.InterNetwork ? 24 : 48;
        return new IpCidr(Mask(bytes, prefixLength), prefixLength);
    }

    public bool Contains(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (_network is null)
        {
            return false;
        }

        var bytes = Normalize(address).GetAddressBytes();
        if (bytes.Length != _network.Length)
        {
            return false;
        }

        var fullBytes = _prefixLength / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (bytes[i] != _network[i])
            {
                return false;
            }
        }

        var remainingBits = _prefixLength % 8;
        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (bytes[fullBytes] & mask) == _network[fullBytes];
    }

    public override string ToString() => $"{new IPAddress(_network)}/{_prefixLength}";

    public bool Equals(IpCidr other) =>
        _prefixLength == other._prefixLength
        && _network.AsSpan().SequenceEqual(other._network);

    public override bool Equals(object? obj) => obj is IpCidr other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_prefixLength);
        hash.AddBytes(_network);
        return hash.ToHashCode();
    }

    public static bool operator ==(IpCidr left, IpCidr right) => left.Equals(right);

    public static bool operator !=(IpCidr left, IpCidr right) => !left.Equals(right);

    private static byte[] Mask(byte[] bytes, int prefixLength)
    {
        var result = (byte[])bytes.Clone();
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;
        if (fullBytes < result.Length && remainingBits > 0)
        {
            result[fullBytes] &= (byte)(0xFF << (8 - remainingBits));
            fullBytes++;
        }

        for (var i = fullBytes; i < result.Length; i++)
        {
            result[i] = 0;
        }

        return result;
    }
}
