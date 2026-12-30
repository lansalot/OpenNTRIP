using System.Net;
using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Core.Networking;
using OpenNTRIP.Web.Data;

namespace OpenNTRIP.Web.Services;

public sealed record SuspiciousEntry(
    string IpAddress,
    int FailureCount,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string Reason,
    string SuggestedCidr,
    string? Asn,
    string? AsnName,
    bool LookupCompleted);

public sealed record BlockedTargetEntry(
    int Id,
    string Target,
    BlockedTargetKind Kind,
    string? Asn,
    string? AsnName,
    string Reason,
    DateTimeOffset BlockedAtUtc);

/// <summary>
/// Tracks failed NTRIP connection attempts per remote IP and owns the persistent block list.
/// Block matching is served from an immutable in-memory snapshot so it can run on the TCP accept
/// path before any request bytes are read. Blocks and reasons are stored in SQLite.
/// </summary>
public sealed class BlockService
{
    private const int DefaultFailureThreshold = 5;
    private const double DefaultFailureWindowMinutes = 10;
    private const int MaxReasonLength = 1000;
    private const int MaxTrackedFailures = 2048;
    private const int MaxSuspiciousEntries = 200;

    private readonly IDbContextFactory<CasterDbContext> _dbFactory;
    private readonly ILogger<BlockService> _logger;
    private readonly NtfyNotifier _ntfy;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<IPAddress, FailureBucket> _failures = new();
    private readonly Dictionary<string, SuspiciousState> _suspicious = new(StringComparer.Ordinal);
    private readonly HashSet<IPAddress> _dismissed = new();
    private BlockSnapshot _snapshot = new([], []);

    public BlockService(
        IDbContextFactory<CasterDbContext> dbFactory,
        IConfiguration configuration,
        ILogger<BlockService> logger,
        NtfyNotifier ntfy)
    {
        _dbFactory = dbFactory;
        _logger = logger;
        _ntfy = ntfy;
        FailureThreshold = Math.Max(1, configuration.GetValue("Blocking:FailureThreshold", DefaultFailureThreshold));
        var windowMinutes = configuration.GetValue("Blocking:FailureWindowMinutes", DefaultFailureWindowMinutes);
        FailureWindow = TimeSpan.FromMinutes(windowMinutes > 0 ? windowMinutes : DefaultFailureWindowMinutes);
    }

    public int FailureThreshold { get; }

    public TimeSpan FailureWindow { get; }

    /// <summary>Fires on TCP threads and mutation callers; Blazor subscribers must marshal with <c>InvokeAsync</c>.</summary>
    public event Action? Changed;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
                await ReloadWithAsync(db, cancellationToken);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load blocked targets from the database.");
        }
    }

    public BlockedTargetEntry? Match(IPAddress address)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        foreach (var rule in snapshot.Rules)
        {
            if (rule.Prefix.Contains(address))
            {
                return rule.Entry;
            }
        }

        return null;
    }

    public IReadOnlyList<SuspiciousEntry> SnapshotSuspicious()
    {
        lock (_gate)
        {
            return _suspicious.Values
                .OrderByDescending(s => s.LastSeen)
                .Select(s => new SuspiciousEntry(
                    s.IpAddress,
                    s.FailureCount,
                    s.FirstSeen,
                    s.LastSeen,
                    s.Reason,
                    (s.ResolvedPrefix ?? IpCidr.DefaultSubnet(s.Address)).ToString(),
                    s.Asn,
                    s.AsnName,
                    s.LookupCompleted))
                .ToList();
        }
    }

    public IReadOnlyList<BlockedTargetEntry> SnapshotBlocked() => Volatile.Read(ref _snapshot).Blocked;

    /// <summary>Records a rejected or malformed connection attempt for <paramref name="address"/>.</summary>
    public void RecordFailure(IPAddress address, string reason)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (Match(address) is not null)
        {
            return;
        }

        var normalized = IpCidr.Normalize(address);
        var ipText = normalized.ToString();
        var now = DateTimeOffset.UtcNow;
        var truncatedReason = Truncate(string.IsNullOrWhiteSpace(reason) ? "Invalid connection attempt." : reason, 500);
        SuspiciousState? started = null;
        var changed = false;

        lock (_gate)
        {
            if (_dismissed.Contains(normalized))
            {
                return;
            }

            if (_failures.Count > MaxTrackedFailures)
            {
                foreach (var stale in _failures.Where(pair => now - pair.Value.LastSeen > FailureWindow)
                             .Select(pair => pair.Key)
                             .ToList())
                {
                    _failures.Remove(stale);
                }
            }

            if (!_failures.TryGetValue(normalized, out var window))
            {
                window = new FailureBucket();
                _failures[normalized] = window;
            }

            window.Timestamps.Enqueue(now);
            while (window.Timestamps.Count > 0 && now - window.Timestamps.Peek() > FailureWindow)
            {
                window.Timestamps.Dequeue();
            }

            window.LastReason = truncatedReason;
            window.LastSeen = now;
            var count = window.Timestamps.Count;
            if (count >= FailureThreshold)
            {
                if (!_suspicious.TryGetValue(ipText, out var state))
                {
                    if (_suspicious.Count >= MaxSuspiciousEntries)
                    {
                        var oldest = _suspicious.Values.OrderBy(s => s.LastSeen).First();
                        _suspicious.Remove(oldest.IpAddress);
                    }

                    state = new SuspiciousState
                    {
                        Address = normalized,
                        IpAddress = ipText,
                        FailureCount = count,
                        FirstSeen = window.Timestamps.Peek(),
                        LastSeen = now,
                        Reason = truncatedReason,
                    };
                    _suspicious[ipText] = state;
                    started = state;
                    changed = true;
                }
                else
                {
                    state.FailureCount = count;
                    state.FirstSeen = window.Timestamps.Peek();
                    state.LastSeen = now;
                    state.Reason = truncatedReason;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        if (started is not null)
        {
            _ = ResolveLookupAsync(started);
        }
    }

    /// <summary>Clears the failure streak for an IP that made a valid connection.</summary>
    public void RecordSuccess(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var normalized = IpCidr.Normalize(address);
        var ipText = normalized.ToString();
        var changed = false;
        lock (_gate)
        {
            _failures.Remove(normalized);
            changed = _suspicious.Remove(ipText);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public bool Dismiss(string ipText)
    {
        if (!IPAddress.TryParse(ipText, out var address))
        {
            return false;
        }

        address = IpCidr.Normalize(address);
        bool changed;
        lock (_gate)
        {
            _failures.Remove(address);
            _dismissed.Add(address);
            changed = _suspicious.Remove(address.ToString());
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    public async Task<string?> BlockIpAsync(string ipText, CancellationToken cancellationToken = default)
    {
        if (!IPAddress.TryParse(ipText, out var address))
        {
            return null;
        }

        address = IpCidr.Normalize(address);
        string reason;
        string? asn = null;
        string? asnName = null;
        lock (_gate)
        {
            if (_suspicious.TryGetValue(address.ToString(), out var state))
            {
                reason = ComposeReason(state);
                asn = state.Asn;
                asnName = state.AsnName;
            }
            else
            {
                reason = "Blocked by operator.";
            }
        }

        var target = address.ToString();
        await AddBlockAsync(target, BlockedTargetKind.Ip, asn, asnName, reason, cancellationToken);
        return target;
    }

    public async Task<string?> BlockAsnCidrAsync(string ipText, CancellationToken cancellationToken = default)
    {
        if (!IPAddress.TryParse(ipText, out var address))
        {
            return null;
        }

        address = IpCidr.Normalize(address);
        var key = address.ToString();
        SuspiciousState? state;
        lock (_gate)
        {
            _suspicious.TryGetValue(key, out state);
        }

        AsnLookupResult? lookup = null;
        if (state is not null)
        {
            try
            {
                lookup = await state.LookupCompletion.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        string? asn;
        string? asnName;
        IpCidr prefix;
        string reason;
        lock (_gate)
        {
            var current = _suspicious.TryGetValue(key, out var found) ? found : state;
            asn = lookup?.Asn ?? current?.Asn;
            asnName = lookup?.Organization ?? current?.AsnName;
            prefix = lookup?.Prefix ?? current?.ResolvedPrefix ?? IpCidr.DefaultSubnet(address);
            var asLabel = asn is null
                ? "CIDR"
                : asnName is null ? asn : $"{asn} {asnName}";
            if (current is not null)
            {
                reason = $"{asLabel} ({prefix}): {ComposeReason(current)} (origin {current.IpAddress})";
            }
            else
            {
                reason = $"{asLabel} ({prefix}): blocked by operator.";
            }
        }

        var target = prefix.ToString();
        await AddBlockAsync(target, BlockedTargetKind.Cidr, asn, asnName, reason, cancellationToken);
        return target;
    }

    /// <summary>Saves an operator-initiated block from the Block page draft. Returns the blocked target text.</summary>
    public async Task<string?> SaveManualBlockAsync(
        string ipText,
        bool promoteToCidr,
        string? reason,
        AsnLookupResult? lookup,
        CancellationToken cancellationToken = default)
    {
        if (!IPAddress.TryParse(ipText, out var address))
        {
            return null;
        }

        address = IpCidr.Normalize(address);
        var prefix = lookup?.Prefix ?? IpCidr.DefaultSubnet(address);
        var target = promoteToCidr ? prefix.ToString() : IpCidr.FromAddress(address).ToString();
        var kind = promoteToCidr ? BlockedTargetKind.Cidr : BlockedTargetKind.Ip;
        var asn = lookup?.Asn;
        var asnName = lookup?.Organization ?? lookup?.Name;
        var storedReason = string.IsNullOrWhiteSpace(reason) ? "Blocked by operator." : reason.Trim();
        await AddBlockAsync(target, kind, asn, asnName, storedReason, cancellationToken);
        return target;
    }

    public async Task<string?> UnblockAsync(int id, CancellationToken cancellationToken = default)
    {
        string? target;
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.BlockedTargets.SingleOrDefaultAsync(b => b.Id == id, cancellationToken);
            if (entity is null)
            {
                return null;
            }

            target = entity.Target;
            db.BlockedTargets.Remove(entity);
            await db.SaveChangesAsync(cancellationToken);
            await ReloadWithAsync(db, cancellationToken);

            if (IpCidr.TryParse(target, out var prefix))
            {
                lock (_gate)
                {
                    foreach (var address in _failures.Keys.Where(prefix.Contains).ToList())
                    {
                        _failures.Remove(address);
                    }

                    _dismissed.RemoveWhere(prefix.Contains);
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }

        Changed?.Invoke();
        return target;
    }

    private async Task AddBlockAsync(
        string target,
        BlockedTargetKind kind,
        string? asn,
        string? asnName,
        string reason,
        CancellationToken cancellationToken)
    {
        var storedReason = Truncate(reason, MaxReasonLength);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var existing = await db.BlockedTargets.SingleOrDefaultAsync(b => b.Target == target, cancellationToken);
            if (existing is null)
            {
                db.BlockedTargets.Add(new BlockedTarget
                {
                    Target = target,
                    Kind = kind,
                    Asn = asn,
                    AsnName = asnName,
                    Reason = storedReason,
                    BlockedAtUtc = DateTimeOffset.UtcNow,
                });
            }
            else
            {
                existing.Kind = kind;
                existing.Asn = asn ?? existing.Asn;
                existing.AsnName = asnName ?? existing.AsnName;
                existing.Reason = storedReason;
            }

            await db.SaveChangesAsync(cancellationToken);
            await ReloadWithAsync(db, cancellationToken);

            if (IpCidr.TryParse(target, out var prefix))
            {
                lock (_gate)
                {
                    foreach (var pair in _suspicious.Where(pair => prefix.Contains(pair.Value.Address)).ToList())
                    {
                        _suspicious.Remove(pair.Key);
                    }

                    foreach (var address in _failures.Keys.Where(prefix.Contains).ToList())
                    {
                        _failures.Remove(address);
                    }
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }

        Changed?.Invoke();
    }

    private async Task ResolveLookupAsync(SuspiciousState state)
    {
        AsnLookupResult? result = null;
        try
        {
            result = await AsnLookup.LookupAsync(state.Address);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Origin ASN lookup failed for {Ip}", state.IpAddress);
        }

        var updated = false;
        SuspiciousEntry? entry = null;
        lock (_gate)
        {
            if (_suspicious.TryGetValue(state.IpAddress, out var current) && ReferenceEquals(current, state))
            {
                state.Asn = result?.Asn;
                state.AsnName = result?.Organization;
                state.ResolvedPrefix = result?.Prefix;
                state.LookupCompleted = true;
                entry = new SuspiciousEntry(
                    state.IpAddress,
                    state.FailureCount,
                    state.FirstSeen,
                    state.LastSeen,
                    state.Reason,
                    (state.ResolvedPrefix ?? IpCidr.DefaultSubnet(state.Address)).ToString(),
                    state.Asn,
                    state.AsnName,
                    state.LookupCompleted);
                updated = true;
            }
        }

        state.LookupCompletion.TrySetResult(result);
        if (updated)
        {
            Changed?.Invoke();
        }

        if (entry is not null)
        {
            await _ntfy.NotifyHammeringAsync(entry);
        }
    }

    private async Task ReloadWithAsync(CasterDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.BlockedTargets.AsNoTracking().ToListAsync(cancellationToken);
        var rules = new List<BlockRule>(rows.Count);
        var entries = new List<BlockedTargetEntry>(rows.Count);
        foreach (var row in rows)
        {
            if (!IpCidr.TryParse(row.Target, out var prefix))
            {
                _logger.LogWarning("Ignoring blocked target with invalid address {Target}", row.Target);
                continue;
            }

            var entry = new BlockedTargetEntry(row.Id, row.Target, row.Kind, row.Asn, row.AsnName, row.Reason, row.BlockedAtUtc);
            entries.Add(entry);
            rules.Add(new BlockRule(prefix, entry));
        }

        var snapshot = new BlockSnapshot(
            rules.ToArray(),
            entries.OrderByDescending(e => e.BlockedAtUtc).ThenBy(e => e.Id).ToArray());
        Volatile.Write(ref _snapshot, snapshot);
    }

    private static string ComposeReason(SuspiciousState state)
    {
        var duration = state.LastSeen - state.FirstSeen;
        return Truncate(
            $"{state.FailureCount} failed connections in {FormatDuration(duration)}; latest: {state.Reason}",
            MaxReasonLength);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 1)
        {
            return "under 1s";
        }

        if (duration.TotalMinutes < 1)
        {
            return $"{(int)duration.TotalSeconds}s";
        }

        return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private sealed record BlockRule(IpCidr Prefix, BlockedTargetEntry Entry);

    private sealed record BlockSnapshot(BlockRule[] Rules, BlockedTargetEntry[] Blocked);

    private sealed class FailureBucket
    {
        public Queue<DateTimeOffset> Timestamps { get; } = new();
        public string LastReason { get; set; } = "";
        public DateTimeOffset LastSeen { get; set; }
    }

    private sealed class SuspiciousState
    {
        public required IPAddress Address { get; init; }
        public required string IpAddress { get; init; }
        public int FailureCount { get; set; }
        public DateTimeOffset FirstSeen { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public string Reason { get; set; } = "";
        public string? Asn { get; set; }
        public string? AsnName { get; set; }
        public IpCidr? ResolvedPrefix { get; set; }
        public bool LookupCompleted { get; set; }
        public TaskCompletionSource<AsnLookupResult?> LookupCompletion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
