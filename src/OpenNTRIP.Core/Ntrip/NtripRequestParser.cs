using System.Text;

namespace OpenNTRIP.Core.Ntrip;

public static class NtripRequestParser
{
    public const int MaxHeaderBytes = 16 * 1024;

    private static readonly byte[] CrLfCrLf = "\r\n\r\n"u8.ToArray();
    private static readonly byte[] LfLf = "\n\n"u8.ToArray();

    /// <summary>
    /// Reads one NTRIP request header block from <paramref name="stream"/>.
    /// Returns <c>null</c> on EOF, oversized headers, or malformed input.
    /// Bytes read past the header terminator are returned in <see cref="NtripRequestReadResult.Leftover"/>
    /// because NTRIP v2 bases may start streaming chunked data immediately after the request.
    /// </summary>
    public static async Task<NtripRequestReadResult?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var buffer = new byte[1024];
        using var collected = new MemoryStream();
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            if (collected.Length > MaxHeaderBytes)
            {
                return null;
            }

            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            collected.Write(buffer, 0, read);

            var span = new ReadOnlySpan<byte>(collected.GetBuffer(), 0, (int)collected.Length);
            var index = span.IndexOf(CrLfCrLf);
            if (index >= 0)
            {
                headerEnd = index + CrLfCrLf.Length;
                continue;
            }

            index = span.IndexOf(LfLf);
            if (index >= 0)
            {
                headerEnd = index + LfLf.Length;
            }
        }

        if (headerEnd > MaxHeaderBytes)
        {
            return null;
        }

        var all = new ReadOnlySpan<byte>(collected.GetBuffer(), 0, (int)collected.Length);
        var headerText = Encoding.ASCII.GetString(all[..headerEnd]);
        var leftover = all[headerEnd..].ToArray();

        return TryParse(headerText, leftover, out var result) ? result : null;
    }

    public static bool TryParse(string headerText, byte[]? leftover, out NtripRequestReadResult result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(headerText))
        {
            return false;
        }

        var lines = headerText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length != 3)
        {
            return false;
        }

        var method = requestLine[0].ToUpperInvariant();
        if (method is not ("GET" or "POST"))
        {
            return false;
        }

        if (!requestLine[2].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = requestLine[1];
        var query = path.IndexOf('?');
        if (query >= 0)
        {
            path = path[..query];
        }

        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        // Only an explicit Ntrip-Version: Ntrip/2.0 header selects v2 framing.
        // Everything else, including HTTP/1.1 requests without the header, is treated as v1.
        var version = headers.TryGetValue("Ntrip-Version", out var ntripVersion)
            && ntripVersion.Contains("2.0", StringComparison.Ordinal)
                ? NtripVersion.V2
                : NtripVersion.V1;

        var request = new NtripRequest(method, path, requestLine[2], headers, version);
        result = new NtripRequestReadResult(request, leftover ?? []);
        return true;
    }

    /// <summary>Extracts the password from an <c>Authorization: Basic</c> header. Username is ignored.</summary>
    public static bool TryGetBasicPassword(NtripRequest request, out string password)
    {
        password = string.Empty;
        var header = request.GetHeader("Authorization");
        if (header is null || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
            var separator = decoded.IndexOf(':');
            password = separator < 0 ? decoded : decoded[(separator + 1)..];
            return separator >= 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
