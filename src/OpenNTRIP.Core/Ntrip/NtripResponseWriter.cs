using System.Globalization;
using System.Text;

namespace OpenNTRIP.Core.Ntrip;

/// <summary>
/// Writes NTRIP responses. v2 responses use HTTP/1.1 framing with chunked data streams;
/// v1 responses use ICY/SOURCETABLE status lines and raw (unchunked) data.
/// </summary>
public static class NtripResponseWriter
{
    private const string V2DataStreamHead =
        "HTTP/1.1 200 OK\r\n" +
        "Ntrip-Version: Ntrip/2.0\r\n" +
        "Cache-Control: no-store, no-cache, max-age=0\r\n" +
        "Pragma: no-cache\r\n" +
        "Connection: close\r\n" +
        "Content-Type: gnss/data\r\n" +
        "Transfer-Encoding: chunked\r\n\r\n";

    private const string V1DataStreamHead = "ICY 200 OK\r\n\r\n";
    private const string V2BaseAcceptedHead = "HTTP/1.1 200 OK\r\nNtrip-Version: Ntrip/2.0\r\nConnection: close\r\n\r\n";

    public static Task WriteDataStreamStartAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        WriteRawAsync(stream, version == NtripVersion.V2 ? V2DataStreamHead : V1DataStreamHead, ct);

    public static async Task WriteDataChunkAsync(Stream stream, ReadOnlyMemory<byte> payload, NtripVersion version, CancellationToken ct)
    {
        if (payload.IsEmpty)
        {
            return;
        }

        if (version == NtripVersion.V1)
        {
            await stream.WriteAsync(payload, ct);
            await stream.FlushAsync(ct);
            return;
        }

        var length = Encoding.ASCII.GetBytes(payload.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
        await stream.WriteAsync(length, ct);
        await stream.WriteAsync(payload, ct);
        await stream.WriteAsync("\r\n"u8.ToArray(), ct);
        await stream.FlushAsync(ct);
    }

    public static Task WriteDataStreamEndAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        version == NtripVersion.V2 ? WriteRawAsync(stream, "0\r\n\r\n", ct) : Task.CompletedTask;

    public static async Task WriteSourcetableAsync(Stream stream, string sourcetable, NtripVersion version, CancellationToken ct)
    {
        var body = Encoding.ASCII.GetBytes(sourcetable);
        var head = version == NtripVersion.V2
            ? $"HTTP/1.1 200 OK\r\nNtrip-Version: Ntrip/2.0\r\nContent-Type: gnss/sourcetable\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"
            : $"SOURCETABLE 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";

        await WriteRawAsync(stream, head, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>
    /// Serves the sourcetable to a regular web browser as a valid HTTP response with a plain-text
    /// body. NTRIP v1 clients expect <c>SOURCETABLE 200 OK</c>, which a browser rejects as malformed.
    /// </summary>
    public static async Task WriteBrowserSourcetableAsync(Stream stream, string sourcetable, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(sourcetable);
        await WriteRawAsync(stream, BuildBrowserSourcetableHead(body.Length), ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>
    /// Headers-only answer to <c>HEAD /</c> (uptime monitors such as UptimeRobot): valid HTTP 200
    /// with the sourcetable's Content-Length but no body.
    /// </summary>
    public static Task WriteBrowserSourcetableHeadAsync(Stream stream, string sourcetable, CancellationToken ct) =>
        WriteRawAsync(stream, BuildBrowserSourcetableHead(Encoding.UTF8.GetByteCount(sourcetable)), ct);

    private static string BuildBrowserSourcetableHead(int bodyLength) =>
        "HTTP/1.1 200 OK\r\n" +
        "Content-Type: text/plain; charset=utf-8\r\n" +
        $"Content-Length: {bodyLength}\r\n" +
        "Connection: close\r\n\r\n";

    /// <summary>HTTP 404 for browser requests to paths other than the sourcetable (e.g. <c>/favicon.ico</c>).</summary>
    public static Task WriteBrowserNotFoundAsync(Stream stream, CancellationToken ct) =>
        WriteRawAsync(
            stream,
            "HTTP/1.1 404 Not Found\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            ct);

    public static Task WriteBasePushAcceptedAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        WriteRawAsync(stream, version == NtripVersion.V2 ? V2BaseAcceptedHead : V1DataStreamHead, ct);

    public static Task WriteUnauthorizedAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        WriteRawAsync(
            stream,
            version == NtripVersion.V2
                ? "HTTP/1.1 401 Unauthorized\r\nNtrip-Version: Ntrip/2.0\r\nWWW-Authenticate: Basic realm=\"OpenNTRIP\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "ERROR - Bad Password\r\n",
            ct);

    public static Task WriteNotFoundAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        WriteRawAsync(
            stream,
            version == NtripVersion.V2
                ? "HTTP/1.1 404 Not Found\r\nNtrip-Version: Ntrip/2.0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "ERROR - Bad Mountpoint\r\n",
            ct);

    public static Task WriteServiceUnavailableAsync(Stream stream, NtripVersion version, CancellationToken ct) =>
        WriteRawAsync(
            stream,
            version == NtripVersion.V2
                ? "HTTP/1.1 503 Service Unavailable\r\nNtrip-Version: Ntrip/2.0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "ERROR - Service Unavailable\r\n",
            ct);

    private static async Task WriteRawAsync(Stream stream, string text, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct);
        await stream.FlushAsync(ct);
    }
}
