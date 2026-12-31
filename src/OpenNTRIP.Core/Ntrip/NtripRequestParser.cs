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
    /// Use <see cref="ReadWithErrorAsync"/> when a diagnostic reason is needed.
    /// </summary>
    public static async Task<NtripRequestReadResult?> ReadAsync(Stream stream, CancellationToken cancellationToken = default) =>
        (await ReadWithErrorAsync(stream, cancellationToken)).Result;

    /// <summary>
    /// Reads one NTRIP request header block and reports why reading failed.
    /// Bytes read past the header terminator are returned in <see cref="NtripRequestReadResult.Leftover"/>
    /// because NTRIP v2 bases may start streaming chunked data immediately after the request.
    /// <see cref="NtripRequestReadOutcome.RawHeaderText"/> always holds whatever text arrived, even on failure.
    /// </summary>
    public static async Task<NtripRequestReadOutcome> ReadWithErrorAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var buffer = new byte[1024];
        using var collected = new MemoryStream();
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            if (collected.Length > MaxHeaderBytes)
            {
                return new NtripRequestReadOutcome(null, $"Request headers exceeded the {MaxHeaderBytes / 1024} KB limit before the header terminator.", SnapshotText(collected));
            }

            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                var text = SnapshotText(collected);
                var error = text.Length == 0
                    ? "Timed out waiting for request headers: no data arrived."
                    : "Timed out waiting for request headers: the data received was not a complete header block.";
                return new NtripRequestReadOutcome(null, error, text);
            }

            if (read == 0)
            {
                var error = collected.Length == 0
                    ? "Connection closed without sending any data."
                    : "Connection closed before the request headers were complete (missing the blank line that terminates the headers).";
                return new NtripRequestReadOutcome(null, error, SnapshotText(collected));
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
            return new NtripRequestReadOutcome(null, $"Request headers exceeded the {MaxHeaderBytes / 1024} KB limit.", SnapshotText(collected));
        }

        var all = new ReadOnlySpan<byte>(collected.GetBuffer(), 0, (int)collected.Length);
        var headerText = Encoding.ASCII.GetString(all[..headerEnd]);
        var leftover = all[headerEnd..].ToArray();

        if (TryParse(headerText, leftover, out var result))
        {
            return new NtripRequestReadOutcome(result, null, headerText);
        }

        return new NtripRequestReadOutcome(
            null,
            "Header block is not a valid NTRIP request (expected 'GET /mount HTTP/1.x', 'POST /mount HTTP/1.x' or 'HEAD / HTTP/1.x').",
            headerText);
    }

    public static bool TryParse(string headerText, byte[]? leftover, out NtripRequestReadResult result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(headerText))
        {
            return false;
        }

        var lines = headerText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var tokens = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        string method;
        string path;
        string httpVersion;
        string? sourcePassword = null;

        if (tokens[0].Equals("SOURCE", StringComparison.OrdinalIgnoreCase))
        {
            // NTRIP v1 base push used by RTKLIB: "SOURCE <password> <mountpoint>".
            // A blank password collapses to two tokens: "SOURCE <mountpoint>".
            string mountPoint;
            if (tokens.Length == 3)
            {
                sourcePassword = tokens[1];
                mountPoint = tokens[2];
            }
            else if (tokens.Length == 2)
            {
                mountPoint = tokens[1];
            }
            else
            {
                return false;
            }

            mountPoint = mountPoint.Trim('/');
            if (mountPoint.Length == 0)
            {
                return false;
            }

            method = "SOURCE";
            path = "/" + mountPoint;
            httpVersion = "SOURCE";
        }
        else
        {
            if (tokens.Length != 3)
            {
                return false;
            }

            method = tokens[0].ToUpperInvariant();
            if (method is not ("GET" or "POST" or "HEAD"))
            {
                return false;
            }

            if (!tokens[2].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            path = tokens[1];
            var query = path.IndexOf('?');
            if (query >= 0)
            {
                path = path[..query];
            }

            if (!path.StartsWith('/'))
            {
                path = "/" + path;
            }

            httpVersion = tokens[2];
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
        // Everything else, including HTTP/1.1 requests without the header and SOURCE pushes, is treated as v1.
        var version = method != "SOURCE"
            && headers.TryGetValue("Ntrip-Version", out var ntripVersion)
            && ntripVersion.Contains("2.0", StringComparison.Ordinal)
                ? NtripVersion.V2
                : NtripVersion.V1;

        var request = new NtripRequest(method, path, httpVersion, headers, version, sourcePassword);
        result = new NtripRequestReadResult(request, leftover ?? [], headerText);
        return true;
    }

    /// <summary>Decodes an <c>Authorization: Basic</c> header into username and password.</summary>
    public static bool TryDecodeBasicCredentials(string? authorizationHeader, out BasicCredentials credentials)
    {
        credentials = null!;
        if (authorizationHeader is null || !authorizationHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authorizationHeader["Basic ".Length..].Trim()));
            var separator = decoded.IndexOf(':');
            if (separator < 0)
            {
                return false;
            }

            credentials = new BasicCredentials(decoded[..separator], decoded[(separator + 1)..]);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Extracts the password from an <c>Authorization: Basic</c> header. Username is ignored.</summary>
    public static bool TryGetBasicPassword(NtripRequest request, out string password)
    {
        if (TryDecodeBasicCredentials(request.GetHeader("Authorization"), out var credentials))
        {
            password = credentials.Password;
            return true;
        }

        password = string.Empty;
        return false;
    }

    private static string SnapshotText(MemoryStream collected) =>
        Encoding.ASCII.GetString(collected.GetBuffer(), 0, (int)Math.Min(collected.Length, MaxHeaderBytes));
}
