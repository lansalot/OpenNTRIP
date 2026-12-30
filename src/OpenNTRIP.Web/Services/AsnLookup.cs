using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OpenNTRIP.Core.Networking;

namespace OpenNTRIP.Web.Services;

public sealed record AsnLookupResult(
    string Asn,
    IpCidr Prefix,
    string? Organization = null,
    string? Name = null,
    string? Country = null,
    string? Rir = null,
    string? LocationCity = null,
    string? LocationCountry = null,
    double? Latitude = null,
    double? Longitude = null);

/// <summary>
/// Best-effort origin ASN, organisation and announced prefix lookup. Uses the free ip.guide API
/// first (ASN, name/organization and BGP prefix); if HTTP fails it falls back to Team Cymru's
/// public DNS zone (origin.asn.cymru.com / origin6.asn.cymru.com), which has no organisation name.
/// Failures return null so callers fall back to a coarse /24 or /48 subnet.
/// </summary>
public static class AsnLookup
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);
    private static readonly IPAddress[] Servers = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")];
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public static async Task<AsnLookupResult?> LookupAsync(IPAddress address, CancellationToken cancellationToken = default)
    {
        var normalized = IpCidr.Normalize(address);
        try
        {
            var viaIpGuide = await LookupIpGuideAsync(normalized, cancellationToken);
            if (viaIpGuide is not null)
            {
                return viaIpGuide;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            // Fall through to the DNS-based lookup below.
        }

        var queryName = BuildQueryName(normalized);
        foreach (var server in Servers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await QueryTxtAsync(queryName, server, cancellationToken);
                var parsed = response is null ? null : ParseCymruResponse(response);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Try the next resolver; connection timeouts and blocked UDP simply fall back.
            }
        }

        return null;
    }

    private static async Task<AsnLookupResult?> LookupIpGuideAsync(IPAddress address, CancellationToken cancellationToken)
    {
        var ip = address.ToString();
        using var response = await Http.GetAsync($"https://ip.guide/{Uri.EscapeDataString(ip)}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("network", out var network) || network.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!network.TryGetProperty("cidr", out var cidrElement)
            || cidrElement.ValueKind != JsonValueKind.String
            || !IpCidr.TryParse(cidrElement.GetString(), out var prefix))
        {
            return null;
        }

        if (!network.TryGetProperty("autonomous_system", out var asElement)
            || asElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? asn = null;
        if (asElement.TryGetProperty("asn", out var asnElement))
        {
            if (asnElement.ValueKind == JsonValueKind.Number && asnElement.TryGetInt32(out var asnNumber))
            {
                asn = $"AS{asnNumber}";
            }
            else if (asnElement.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(asnElement.GetString()))
            {
                var value = asnElement.GetString()!.Trim();
                asn = value.StartsWith("AS", StringComparison.OrdinalIgnoreCase) ? value.ToUpperInvariant() : "AS" + value;
            }
        }

        if (asn is null)
        {
            return null;
        }

        var organization = TryGetString(asElement, "organization") ?? TryGetString(asElement, "name");
        var name = TryGetString(asElement, "name");
        var country = TryGetString(asElement, "country");
        var rir = TryGetString(asElement, "rir");

        string? city = null;
        string? locationCountry = null;
        double? latitude = null;
        double? longitude = null;
        if (root.TryGetProperty("location", out var location) && location.ValueKind == JsonValueKind.Object)
        {
            city = TryGetString(location, "city");
            locationCountry = TryGetString(location, "country");
            latitude = TryGetDouble(location, "latitude");
            longitude = TryGetDouble(location, "longitude");
        }

        return new AsnLookupResult(
            asn,
            prefix,
            organization,
            name,
            country,
            rir,
            city,
            locationCountry,
            latitude,
            longitude);
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text.Trim();
            }
        }

        return null;
    }

    private static double? TryGetDouble(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number))
        {
            return number;
        }

        return null;
    }

    public static string BuildQueryName(IPAddress address)
    {
        var normalized = IpCidr.Normalize(address);
        if (normalized.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = normalized.GetAddressBytes();
            return $"{bytes[3]}.{bytes[2]}.{bytes[1]}.{bytes[0]}.origin.asn.cymru.com";
        }

        var addressBytes = normalized.GetAddressBytes();
        var builder = new StringBuilder(addressBytes.Length * 4 + 24);
        for (var i = addressBytes.Length - 1; i >= 0; i--)
        {
            builder.Append((addressBytes[i] & 0x0F).ToString("x"));
            builder.Append('.');
            builder.Append(((addressBytes[i] >> 4) & 0x0F).ToString("x"));
            builder.Append('.');
        }

        builder.Append("origin6.asn.cymru.com");
        return builder.ToString();
    }

    /// <summary>Parses a Team Cymru TXT value: <c>"ASN | BGP Prefix | CC | Registry | Allocated"</c>.</summary>
    public static AsnLookupResult? ParseCymruResponse(string text)
    {
        var fields = text.Split('|', StringSplitOptions.TrimEntries);
        if (fields.Length < 2)
        {
            return null;
        }

        var asnToken = fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrEmpty(asnToken))
        {
            return null;
        }

        var asn = asnToken.StartsWith("AS", StringComparison.OrdinalIgnoreCase)
            ? asnToken.ToUpperInvariant()
            : "AS" + asnToken;

        var prefixToken = fields[1]
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        if (prefixToken is null || !IpCidr.TryParse(prefixToken, out var prefix))
        {
            return null;
        }

        var country = fields.Length > 2 && fields[2].Length > 0 ? fields[2] : null;
        var rir = fields.Length > 3 && fields[3].Length > 0 ? fields[3] : null;
        return new AsnLookupResult(asn, prefix, Country: country, Rir: rir);
    }

    private static async Task<string?> QueryTxtAsync(string name, IPAddress server, CancellationToken cancellationToken)
    {
        var query = BuildDnsQuery(name, out var id);
        using var udp = new UdpClient(server.AddressFamily);
        udp.Connect(new IPEndPoint(server, 53));
        await udp.SendAsync(query, query.Length);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(QueryTimeout);
        var result = await udp.ReceiveAsync().WaitAsync(timeout.Token);
        return ParseDnsTxtResponse(result.Buffer, id);
    }

    private static byte[] BuildDnsQuery(string name, out ushort id)
    {
        id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        using var buffer = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0x0100); // recursion desired
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], 1); // one question
        buffer.Write(header);

        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length > 63)
            {
                throw new InvalidOperationException("DNS label is too long.");
            }

            buffer.WriteByte((byte)bytes.Length);
            buffer.Write(bytes);
        }

        buffer.WriteByte(0);
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail[0..2], 16); // TXT
        BinaryPrimitives.WriteUInt16BigEndian(tail[2..4], 1); // IN
        buffer.Write(tail);
        return buffer.ToArray();
    }

    private static string? ParseDnsTxtResponse(byte[] response, ushort expectedId)
    {
        if (response.Length < 12)
        {
            return null;
        }

        if (BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(0, 2)) != expectedId)
        {
            return null;
        }

        var flags = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2, 2));
        if ((flags & 0x8000) == 0 || (flags & 0x000F) != 0)
        {
            return null;
        }

        var questionCount = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(4, 2));
        var answerCount = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6, 2));
        var offset = 12;

        for (var i = 0; i < questionCount; i++)
        {
            if (!SkipName(response, ref offset) || offset + 4 > response.Length)
            {
                return null;
            }

            offset += 4;
        }

        for (var i = 0; i < answerCount; i++)
        {
            if (!SkipName(response, ref offset) || offset + 10 > response.Length)
            {
                return null;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset, 2));
            var klass = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 2, 2));
            var dataLength = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 8, 2));
            offset += 10;
            if (offset + dataLength > response.Length)
            {
                return null;
            }

            if (type == 16 && klass == 1)
            {
                var txt = ParseTxtRdata(response.AsSpan(offset, dataLength));
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    return txt;
                }
            }

            offset += dataLength;
        }

        return null;
    }

    private static bool SkipName(byte[] data, ref int offset)
    {
        var guard = 0;
        while (offset < data.Length && guard++ < 128)
        {
            var length = data[offset];
            if (length == 0)
            {
                offset++;
                return true;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (offset + 1 >= data.Length)
                {
                    return false;
                }

                offset += 2;
                return true;
            }

            if ((length & 0xC0) != 0)
            {
                return false;
            }

            offset += length + 1;
            if (offset > data.Length)
            {
                return false;
            }
        }

        return false;
    }

    private static string ParseTxtRdata(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder();
        var offset = 0;
        while (offset < data.Length)
        {
            var length = data[offset++];
            if (offset + length > data.Length)
            {
                break;
            }

            builder.Append(Encoding.UTF8.GetString(data.Slice(offset, length)));
            offset += length;
        }

        return builder.ToString();
    }
}
