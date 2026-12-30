using System.Collections.Concurrent;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Web.Services;

public enum CasterRole
{
    Base,
    Rover,
}

/// <summary>Mutable live-connection state. Never persisted; the DB only stores mount points and settings.</summary>
public sealed class CasterSession
{
    public Guid Id { get; } = Guid.NewGuid();
    public required CasterRole Role { get; init; }
    public required string MountPoint { get; init; }
    public required string RemoteAddress { get; init; }

    /// <summary>Client software as reported by <c>User-Agent</c> (falling back to <c>Source-Agent</c>), or null when absent.</summary>
    public string? UserAgent { get; init; }

    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.UtcNow;
    public GnssPosition? Position { get; set; }
}

/// <summary>
/// In-memory view of connected bases and rovers, shared between <see cref="NtripCasterService"/>
/// (TCP threads) and Blazor pages. <see cref="Changed"/> can fire on any thread; Blazor subscribers
/// must marshal with <c>InvokeAsync</c>.
/// </summary>
public sealed class CasterRegistry
{
    private readonly ConcurrentDictionary<Guid, CasterSession> _sessions = new();

    public event Action? Changed;

    /// <summary>Fires when mount point configuration changes so pages such as the map can reload it.</summary>
    public event Action? MountPointsChanged;

    public CasterSession Add(CasterRole role, string mountPoint, string remoteAddress, string? userAgent = null)
    {
        var session = new CasterSession
        {
            Role = role,
            MountPoint = mountPoint,
            RemoteAddress = remoteAddress,
            UserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent.Trim(),
        };
        _sessions[session.Id] = session;
        RaiseChanged();
        return session;
    }

    public void Remove(Guid id)
    {
        if (_sessions.TryRemove(id, out _))
        {
            RaiseChanged();
        }
    }

    public void UpdatePosition(Guid id, GnssPosition? position)
    {
        if (_sessions.TryGetValue(id, out var session))
        {
            session.Position = position;
            RaiseChanged();
        }
    }

    public void NotifyMountPointsChanged() => MountPointsChanged?.Invoke();

    public IReadOnlyList<CasterSession> Snapshot() =>
    [
        .. _sessions.Values
            .OrderBy(s => s.Role)
            .ThenBy(s => s.MountPoint, StringComparer.Ordinal)
            .ThenBy(s => s.ConnectedAt),
    ];

    private void RaiseChanged() => Changed?.Invoke();
}
