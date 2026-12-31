namespace OpenNTRIP.Core.Ntrip;

public enum NtripVersion
{
    V1 = 1,
    V2 = 2,
}

/// <summary>A parsed NTRIP request header block. Basic username is ignored; the mount point comes from the path.</summary>
public sealed record NtripRequest(
    string Method,
    string Path,
    string HttpVersion,
    IReadOnlyDictionary<string, string> Headers,
    NtripVersion Version,
    string? SourcePassword = null)
{
    /// <summary>An empty or root path requests the sourcetable.</summary>
    public bool IsSourcetableRequest => MountPoint.Length == 0;

    /// <summary>Mount point name without the leading slash. Case-sensitive.</summary>
    public string MountPoint => Path is "/" ? "" : Uri.UnescapeDataString(Path.Trim('/'));

    /// <summary>
    /// NTRIP v1 base push used by RTKLIB and similar servers: <c>SOURCE &lt;password&gt; &lt;mountpoint&gt;</c>.
    /// The password sits on the request line instead of an Authorization header.
    /// </summary>
    public bool IsSourceRequest => Method == "SOURCE";

    /// <summary>Direction: POST and SOURCE push corrections from a base, GET pulls them to a rover.</summary>
    public bool IsBasePush => Method is "POST" or "SOURCE";

    /// <summary>
    /// HTTP <c>HEAD</c> request, sent by uptime monitors (e.g. UptimeRobot) and some web clients.
    /// Never an NTRIP client; answered as plain HTTP with headers only and treated as informational.
    /// </summary>
    public bool IsHeadRequest => Method == "HEAD";

    /// <summary>
    /// A regular web browser (not an NTRIP client) asking for a resource, e.g. a user typing
    /// <c>http://host:2101/</c> in the address bar. NTRIP clients never send <c>Accept: text/html</c>
    /// or a <c>Mozilla/</c> user agent, and an explicit <c>Ntrip-Version: Ntrip/2.0</c> header always
    /// marks the request as NTRIP.
    /// </summary>
    public bool IsBrowserRequest =>
        Method == "GET"
        && Version == NtripVersion.V1
        && (GetHeader("User-Agent")?.StartsWith("Mozilla/", StringComparison.OrdinalIgnoreCase) == true
            || GetHeader("Accept")?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true
            || Headers.Keys.Any(key => key.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)));

    public string? GetHeader(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

public sealed record NtripRequestReadResult(NtripRequest Request, byte[] Leftover, string RawText = "");

/// <summary>Outcome of reading a request header block. <see cref="RawHeaderText"/> is whatever arrived, even when the read failed.</summary>
public sealed record NtripRequestReadOutcome(NtripRequestReadResult? Result, string? Error, string RawHeaderText);

public sealed record BasicCredentials(string Username, string Password);
