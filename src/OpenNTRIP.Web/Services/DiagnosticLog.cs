namespace OpenNTRIP.Web.Services;

public enum DiagnosticSeverity
{
    Info,
    Success,
    Warning,
    Error,
    Blocked,
}

/// <summary>
/// One line in the management-UI diagnostic panel. <see cref="Password"/> carries the password received
/// over NTRIP Basic auth in plaintext for operator troubleshooting. Entries live in memory only: never
/// write them to ILogger, disk, or the NTRIP wire.
/// </summary>
public sealed record DiagnosticEntry(
    DateTimeOffset Timestamp,
    string RemoteAddress,
    string Event,
    DiagnosticSeverity Severity,
    string Message,
    string? Username = null,
    string? Password = null,
    string? RawRequest = null);

/// <summary>Bounded in-memory ring buffer of NTRIP connection events, shown on the Home page.</summary>
public sealed class DiagnosticLog
{
    public const int Capacity = 500;

    private readonly object _gate = new();
    private readonly LinkedList<DiagnosticEntry> _entries = new();

    /// <summary>Fires on TCP threads; Blazor subscribers must marshal with <c>InvokeAsync</c>.</summary>
    public event Action? Changed;

    public void Add(DiagnosticEntry entry)
    {
        lock (_gate)
        {
            _entries.AddFirst(entry);
            while (_entries.Count > Capacity)
            {
                _entries.RemoveLast();
            }
        }

        Changed?.Invoke();
    }

    public IReadOnlyList<DiagnosticEntry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }

        Changed?.Invoke();
    }
}
