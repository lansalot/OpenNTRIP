namespace OpenNTRIP.Core.Ntrip;

public enum NtripVersion
{
    V1 = 1,
    V2 = 2,
}

/// <summary>A parsed NTRIP request header block. Username is ignored; the mount point comes from the path.</summary>
public sealed record NtripRequest(
    string Method,
    string Path,
    string HttpVersion,
    IReadOnlyDictionary<string, string> Headers,
    NtripVersion Version)
{
    /// <summary>An empty or root path requests the sourcetable.</summary>
    public bool IsSourcetableRequest => MountPoint.Length == 0;

    /// <summary>Mount point name without the leading slash. Case-sensitive.</summary>
    public string MountPoint => Path is "/" ? "" : Uri.UnescapeDataString(Path.Trim('/'));

    /// <summary>Direction convention: POST pushes corrections from a base, GET pulls them to a rover.</summary>
    public bool IsBasePush => Method == "POST";

    public string? GetHeader(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

public sealed record NtripRequestReadResult(NtripRequest Request, byte[] Leftover, string RawText = "");

/// <summary>Outcome of reading a request header block. <see cref="RawHeaderText"/> is whatever arrived, even when the read failed.</summary>
public sealed record NtripRequestReadOutcome(NtripRequestReadResult? Result, string? Error, string RawHeaderText);

public sealed record BasicCredentials(string Username, string Password);
