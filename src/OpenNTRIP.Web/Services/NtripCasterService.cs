using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Core.Casting;
using OpenNTRIP.Core.Networking;
using OpenNTRIP.Core.Ntrip;
using OpenNTRIP.Web.Data;

namespace OpenNTRIP.Web.Services;

/// <summary>
/// Owns the raw TCP listener for the NTRIP protocol (default port 2101). Deliberately separate from the
/// ASP.NET Core HTTP pipeline: NTRIP connections are long-lived byte streams, not HTTP request/response.
/// Every connection outcome, including failure reasons and received passwords, is written to
/// <see cref="DiagnosticLog"/> for the management-UI diagnostic panel.
/// </summary>
public sealed class NtripCasterService(
    IDbContextFactory<CasterDbContext> dbFactory,
    MountPointAuthenticator authenticator,
    CasterRegistry registry,
    DiagnosticLog diagnostics,
    BlockService blocks,
    IConfiguration configuration,
    ILogger<NtripCasterService> logger) : BackgroundService
{
    private static readonly TimeSpan RequestHeaderTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BindRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BaseIdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RoverWriteTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, ConnectedBase> _bases = new(StringComparer.Ordinal);
    private readonly int _port = configuration.GetValue("Ntrip:Port", 2101);
    private readonly string? _address = configuration["Ntrip:Address"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listeners = await StartListenersAsync(stoppingToken);
        if (listeners.Count == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(listeners.Select(listener => AcceptLoopAsync(listener, stoppingToken)));
        }
        finally
        {
            foreach (var listener in listeners)
            {
                listener.Stop();
            }
        }
    }

    private async Task<List<TcpListener>> StartListenersAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var listeners = new List<TcpListener>();
            ListenAddresses? resolved = null;
            try
            {
                resolved = ListenAddressResolver.Resolve(_address);
                if (resolved.Any)
                {
                    var listener = new TcpListener(IPAddress.IPv6Any, _port);
                    listener.Server.DualMode = true;
                    listener.Start();
                    listeners.Add(listener);
                }
                else
                {
                    foreach (var address in resolved.Addresses)
                    {
                        var listener = new TcpListener(address, _port);
                        listener.Start();
                        listeners.Add(listener);
                    }
                }

                var target = resolved.Any
                    ? $"all interfaces, TCP port {_port}"
                    : $"{string.Join(", ", resolved.Addresses)}, TCP port {_port}";
                logger.LogInformation("NTRIP caster listening on {Target}", target);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, "-", "Listener", DiagnosticSeverity.Info,
                    $"NTRIP listener started on {target}."));
                return listeners;
            }
            catch (Exception ex) when (ex is SocketException or InvalidOperationException)
            {
                foreach (var listener in listeners)
                {
                    listener.Stop();
                }

                logger.LogError(
                    ex,
                    "NTRIP caster failed to bind {Address} on TCP port {Port}; retrying in {DelaySeconds}s",
                    _address ?? ListenAddressResolver.Wildcard, _port, BindRetryDelay.TotalSeconds);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, "-", "Listener", DiagnosticSeverity.Error,
                    $"Failed to bind {_address ?? ListenAddressResolver.Wildcard} on TCP port {_port}: {ex.Message}"));

                try
                {
                    await Task.Delay(BindRetryDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return new List<TcpListener>();
                }
            }
        }

        return new List<TcpListener>();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex)
            {
                logger.LogWarning(ex, "NTRIP accept failed");
                continue;
            }

            _ = HandleClientAsync(client, stoppingToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken stoppingToken)
    {
        using (client)
        {
            var remoteEndPoint = client.Client.RemoteEndPoint as IPEndPoint;
            var remoteAddress = remoteEndPoint?.Address;
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            string? rawHeader = null;
            try
            {
                client.NoDelay = true;

                // Block-list check runs before reading any request bytes and before replying.
                if (remoteAddress is not null && blocks.Match(remoteAddress) is { } blocked)
                {
                    diagnostics.Add(new DiagnosticEntry(
                        DateTimeOffset.UtcNow, remote, "Blocked", DiagnosticSeverity.Blocked,
                        $"Dropped connection from blocked target '{blocked.Target}': {blocked.Reason}"));
                    return;
                }

                var stream = client.GetStream();
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Connection", DiagnosticSeverity.Info, "TCP connection accepted."));

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                headerCts.CancelAfter(RequestHeaderTimeout);
                var outcome = await NtripRequestParser.ReadWithErrorAsync(stream, headerCts.Token);
                rawHeader = outcome.RawHeaderText;

                if (outcome.Result is null)
                {
                    if (!stoppingToken.IsCancellationRequested)
                    {
                        var error = outcome.Error ?? "Malformed request.";
                        diagnostics.Add(new DiagnosticEntry(
                            DateTimeOffset.UtcNow, remote, "Request", DiagnosticSeverity.Error,
                            error,
                            RawRequest: Printable(outcome.RawHeaderText)));
                        if (remoteAddress is not null)
                        {
                            blocks.RecordFailure(remoteAddress, error);
                        }
                    }

                    return;
                }

                await RouteAsync(outcome.Result, stream, remote, remoteAddress, stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "NTRIP connection from {Remote} failed", remote);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Connection", DiagnosticSeverity.Error,
                    $"Unhandled error while handling the connection: {ex.GetType().Name}: {ex.Message}",
                    RawRequest: rawHeader is null ? null : Printable(rawHeader)));
            }
        }
    }

    private async Task RouteAsync(
        NtripRequestReadResult read,
        Stream stream,
        string remote,
        IPAddress? remoteAddress,
        CancellationToken ct)
    {
        var request = read.Request;
        var raw = Printable(read.RawText);

        string? username = null;
        string? password = null;
        var credentialsNote = "No Authorization header sent.";
        if (request.IsSourceRequest)
        {
            // RTKLIB-style NTRIP v1 base push: "SOURCE <password> <mountpoint>" carries the password on the request line.
            password = request.SourcePassword;
            credentialsNote = string.IsNullOrEmpty(password)
                ? "SOURCE request carried no password."
                : $"SOURCE request password '{password}' (from the first request line).";
        }
        else
        {
            var authHeader = request.GetHeader("Authorization");
            if (authHeader is not null)
            {
                if (NtripRequestParser.TryDecodeBasicCredentials(authHeader, out var credentials))
                {
                    username = credentials.Username;
                    password = credentials.Password;
                    credentialsNote = $"Basic auth username '{username}', password '{password}'.";
                }
                else
                {
                    credentialsNote = $"Authorization header is not decodable Basic auth: '{authHeader}'.";
                }
            }
        }

        var userAgent = request.GetHeader("User-Agent");
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            userAgent = request.GetHeader("Source-Agent");
        }
        userAgent = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent.Trim();

        var requestDescription = request.IsSourceRequest
            ? $"SOURCE {request.MountPoint} (NTRIP v1 base push)"
            : request.IsHeadRequest
                ? $"{request.Method} {request.Path} ({request.HttpVersion}, HTTP probe)"
                : $"{request.Method} {request.Path} ({request.HttpVersion}, NTRIP v{(int)request.Version})";
        diagnostics.Add(new DiagnosticEntry(
            DateTimeOffset.UtcNow, remote, "Request", DiagnosticSeverity.Info,
            $"{requestDescription}. {credentialsNote}",
            username, password, raw));

        if (request.IsHeadRequest)
        {
            if (request.IsSourcetableRequest)
            {
                var table = await BuildSourcetableAsync(ct);
                await NtripResponseWriter.WriteBrowserSourcetableHeadAsync(stream, table, ct);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Sourcetable", DiagnosticSeverity.Info,
                    "Replied HTTP 200 OK (headers only) to HEAD / from an uptime monitor or web client.",
                    username, password));
            }
            else
            {
                await NtripResponseWriter.WriteBrowserNotFoundAsync(stream, ct);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Request", DiagnosticSeverity.Info,
                    $"Replied HTTP 404 (headers only) to HEAD '{request.Path}'; HEAD probes only answer on '/'.",
                    username, password));
            }

            if (remoteAddress is not null)
            {
                blocks.RecordSuccess(remoteAddress);
            }

            return;
        }

        if (request.IsSourcetableRequest)
        {
            var table = await BuildSourcetableAsync(ct);
            if (request.IsBrowserRequest)
            {
                await NtripResponseWriter.WriteBrowserSourcetableAsync(stream, table, ct);
                if (remoteAddress is not null)
                {
                    blocks.RecordSuccess(remoteAddress);
                }

                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Sourcetable", DiagnosticSeverity.Success,
                    "Served sourcetable to a web browser as HTTP text/plain.",
                    username, password));
                return;
            }

            await NtripResponseWriter.WriteSourcetableAsync(stream, table, request.Version, ct);
            if (remoteAddress is not null)
            {
                blocks.RecordSuccess(remoteAddress);
            }

            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Sourcetable", DiagnosticSeverity.Success,
                $"Served sourcetable over NTRIP v{(int)request.Version}.",
                username, password));
            return;
        }

        if (request.IsBrowserRequest)
        {
            await NtripResponseWriter.WriteBrowserNotFoundAsync(stream, ct);
            var browser404Reason = $"Unsupported web browser request for '{request.Path}' (HTTP 404).";
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Request", DiagnosticSeverity.Warning,
                $"Sent HTTP 404 to web browser request for '{request.Path}' (only '/' serves the sourcetable).",
                username, password));
            if (remoteAddress is not null)
            {
                blocks.RecordFailure(remoteAddress, browser404Reason);
            }

            return;
        }

        var auth = await authenticator.AuthenticateAsync(request.MountPoint, password, request.IsBasePush, ct);
        if (auth.Access == MountPointAccess.NotFound)
        {
            await NtripResponseWriter.WriteNotFoundAsync(stream, request.Version, ct);
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Mount point", DiagnosticSeverity.Error,
                $"Sent 404: {auth.Message}", username, password));
            if (remoteAddress is not null)
            {
                blocks.RecordFailure(remoteAddress, $"Mount point '{request.MountPoint}' not found (HTTP 404).");
            }

            return;
        }

        if (auth.Access == MountPointAccess.Unauthorized)
        {
            await NtripResponseWriter.WriteUnauthorizedAsync(stream, request.Version, ct);
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Authentication", DiagnosticSeverity.Error,
                $"Sent 401: {auth.Message}", username, password));
            if (remoteAddress is not null)
            {
                blocks.RecordFailure(remoteAddress, $"Authentication rejected for mount point '{request.MountPoint}' (HTTP 401).");
            }

            return;
        }

        var descriptor = auth.MountPoint!;
        if (request.IsBasePush)
        {
            if (descriptor.SelectNearestBase)
            {
                // Virtual mount points only relay; they never accept a base push.
                await NtripResponseWriter.WriteServiceUnavailableAsync(stream, request.Version, ct);
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Error,
                    $"Rejected base push on '{descriptor.Name}': this is a virtual nearest-base mount point and does not accept base pushes. Register a normal mount point for the base to push to.",
                    username, password));
                return;
            }

            await HandleBaseAsync(descriptor, auth.Message, request.Version, read.Leftover, stream, remote, remoteAddress, userAgent, username, password, ct);
        }
        else
        {
            await HandleRoverAsync(descriptor, auth.Message, request.Version, read.Leftover, stream, remote, remoteAddress, userAgent, username, password, ct);
        }
    }

    /// <summary>
    /// Base push (POST). Reads raw bytes and re-broadcasts them to every rover subscribed to this
    /// mount point. Base payloads are not de-chunked: NTRIP v2 chunk framing from the base is relayed as data.
    /// </summary>
    private async Task HandleBaseAsync(
        MountPointDescriptor descriptor,
        string authMessage,
        NtripVersion version,
        byte[] leftover,
        Stream stream,
        string remote,
        IPAddress? remoteAddress,
        string? userAgent,
        string? username,
        string? password,
        CancellationToken ct)
    {
        var configuredPosition = descriptor.Latitude is { } latitude
            && descriptor.Longitude is { } longitude
            ? new GnssPosition(latitude, longitude)
            : (GnssPosition?)null;
        var connection = new ConnectedBase(
            descriptor.Name, configuredPosition, descriptor.UseStreamPosition, remote, ct);

        ConnectedBase? previous = null;
        while (true)
        {
            if (_bases.TryAdd(descriptor.Name, connection))
            {
                break;
            }

            if (!_bases.TryGetValue(descriptor.Name, out var existing))
            {
                continue;
            }

            // An authenticated base push replaces the current base connection. This recovers
            // immediately from a half-open or silent session that would otherwise hold the slot.
            if (!_bases.TryUpdate(descriptor.Name, connection, existing))
            {
                continue;
            }

            previous = existing;
            existing.Abort($"replaced by new base push from {remote}");
            break;
        }

        if (remoteAddress is not null)
        {
            blocks.RecordSuccess(remoteAddress);
        }

        var session = registry.Add(CasterRole.Base, descriptor.Name, remote, userAgent);
        connection.SessionId = session.Id;
        if (connection.Position is { } initialPosition)
        {
            registry.UpdatePosition(session.Id, initialPosition);
        }

        // Always scan the stream for RTCM 1005/1006 station coordinates so switching the mount
        // point to the stream position takes effect immediately for the live connection.
        void ObserveStreamPosition(ReadOnlySpan<byte> data)
        {
            if (connection.ObserveStream(data, out var position))
            {
                registry.UpdatePosition(session.Id, position);
            }
        }

        var acceptedMessage = $"Base push accepted on '{descriptor.Name}' (NTRIP v{(int)version}).";
        if (previous is not null)
        {
            var now = DateTimeOffset.UtcNow;
            var lastData = previous.LastDataAt is { } last
                ? $"last data {(now - last).TotalSeconds:F0}s ago"
                : "no data received";
            acceptedMessage +=
                $" Replaced existing connection from {previous.Remote} " +
                $"(connected {(now - previous.ConnectedAt).TotalMinutes:F1} min ago; {lastData}).";
        }

        diagnostics.Add(new DiagnosticEntry(
            DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Success,
            $"{acceptedMessage} {authMessage}",
            username, password));
        try
        {
            await NtripResponseWriter.WriteBasePushAcceptedAsync(stream, version, connection.Lifetime);
            if (leftover.Length > 0)
            {
                connection.MarkData();
                ObserveStreamPosition(leftover);
                await BroadcastAsync(connection, leftover, connection.Lifetime);
            }

            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(connection.Lifetime);
            var buffer = new byte[4096];
            var timedOut = false;
            while (true)
            {
                readCts.CancelAfter(BaseIdleTimeout);
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, readCts.Token);
                }
                catch (OperationCanceledException)
                    when (!connection.Lifetime.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    timedOut = true;
                    diagnostics.Add(new DiagnosticEntry(
                        DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Warning,
                        $"Base on '{descriptor.Name}' timed out after {BaseIdleTimeout.TotalSeconds:F0}s without data.",
                        username, password));
                    break;
                }

                readCts.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0)
                {
                    break;
                }

                connection.MarkData();
                ObserveStreamPosition(buffer.AsSpan(0, read));
                await BroadcastAsync(connection, buffer.AsMemory(0, read), connection.Lifetime);
            }

            if (!timedOut)
            {
                diagnostics.Add(new DiagnosticEntry(
                    DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Info,
                    $"Base on '{descriptor.Name}' disconnected.", username, password));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Warning,
                $"Base on '{descriptor.Name}' connection ended: {connection.AbortReason ?? "aborted"}.",
                username, password));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Base", DiagnosticSeverity.Warning,
                $"Base on '{descriptor.Name}' connection ended: {ex.Message}", username, password));
        }
        finally
        {
            // Only remove this connection if it still owns the mount point; a replacement may
            // already be installed by a newer base push.
            ((ICollection<KeyValuePair<string, ConnectedBase>>)_bases)
                .Remove(new KeyValuePair<string, ConnectedBase>(descriptor.Name, connection));
            connection.StopRovers();
            registry.Remove(session.Id);
            connection.Dispose();
        }
    }

    /// <summary>
    /// Applies edited mount point coordinates or a <c>UseStreamPosition</c> change to a currently
    /// connected base without requiring it to reconnect, and notifies pages that mount point data changed.
    /// </summary>
    public void ApplyMountPointConfig(string mountPointName, double? latitude, double? longitude, bool useStreamPosition)
    {
        if (_bases.TryGetValue(mountPointName, out var connection))
        {
            var configuredPosition = latitude is { } lat && longitude is { } lon
                ? new GnssPosition(lat, lon)
                : (GnssPosition?)null;
            connection.UpdateConfig(configuredPosition, useStreamPosition);
            if (connection.SessionId != Guid.Empty)
            {
                registry.UpdatePosition(connection.SessionId, connection.Position);
            }
        }

        registry.NotifyMountPointsChanged();
    }

    private async Task BroadcastAsync(ConnectedBase connection, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        foreach (var rover in connection.Rovers.Values)
        {
            try
            {
                await rover.SendAsync(payload, ct);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                connection.Rovers.TryRemove(rover.Id, out _);
                rover.Abort();
            }
        }
    }

    /// <summary>
    /// Rover pull (GET). For a concrete mount point the rover is attached to that base. For a virtual
    /// mount point (<see cref="MountPointDescriptor.SelectNearestBase"/>) the rover's NMEA GGA sentences
    /// drive <see cref="NearestBaseSelector"/> and the subscription switches when the nearest base changes.
    /// </summary>
    private async Task HandleRoverAsync(
        MountPointDescriptor descriptor,
        string authMessage,
        NtripVersion version,
        byte[] leftover,
        Stream stream,
        string remote,
        IPAddress? remoteAddress,
        string? userAgent,
        string? username,
        string? password,
        CancellationToken ct)
    {
        ConnectedBase? subscribed = null;
        if (!descriptor.SelectNearestBase && !_bases.TryGetValue(descriptor.Name, out subscribed))
        {
            await NtripResponseWriter.WriteServiceUnavailableAsync(stream, version, ct);
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Rover", DiagnosticSeverity.Error,
                $"Rejected rover pull on '{descriptor.Name}': no base is currently connected to this mount point. (Rover pulls must use GET; a base must push with POST, or with 'SOURCE <password> <mountpoint>' for NTRIP v1 servers such as RTKLIB. A base pushing with GET is treated as a rover pull.)",
                username, password));
            return;
        }

        if (remoteAddress is not null)
        {
            blocks.RecordSuccess(remoteAddress);
        }

        var session = registry.Add(CasterRole.Rover, descriptor.Name, remote, userAgent);
        var rover = new RoverConnection(stream, version, ct);
        subscribed?.Rovers[rover.Id] = rover;
        diagnostics.Add(new DiagnosticEntry(
            DateTimeOffset.UtcNow, remote, "Rover", DiagnosticSeverity.Success,
            descriptor.SelectNearestBase
                ? $"Rover pull accepted on virtual mount point '{descriptor.Name}' (NTRIP v{(int)version}); waiting for NMEA GGA to pick the nearest base. {authMessage}"
                : $"Rover pull accepted on '{descriptor.Name}' (NTRIP v{(int)version}). {authMessage}",
            username, password));

        try
        {
            await NtripResponseWriter.WriteDataStreamStartAsync(stream, version, rover.Lifetime);

            var buffer = new byte[1024];
            var pending = new StringBuilder();
            var lines = new List<string>(4);

            // Rover uploads are NMEA GGA sentences. They drive nearest-base routing on virtual
            // mount points and provide the rover position shown on the map for every mount point.
            void ProcessRoverUpload(ReadOnlySpan<byte> data)
            {
                pending.Append(Encoding.ASCII.GetString(data));
                ExtractLines(pending, lines);
                foreach (var line in lines)
                {
                    if (!GgaParser.TryParse(line, out var position))
                    {
                        continue;
                    }

                    registry.UpdatePosition(session.Id, position);
                    if (descriptor.SelectNearestBase)
                    {
                        subscribed = ResubscribeToNearest(rover, subscribed, position);
                    }
                }

                lines.Clear();
            }

            if (leftover.Length > 0)
            {
                ProcessRoverUpload(leftover);
            }

            while (true)
            {
                var read = await stream.ReadAsync(buffer, rover.Lifetime);
                if (read == 0)
                {
                    break;
                }

                ProcessRoverUpload(buffer.AsSpan(0, read));
            }

            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Rover", DiagnosticSeverity.Info,
                $"Rover on '{descriptor.Name}' disconnected.", username, password));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Rover", DiagnosticSeverity.Info,
                $"Rover on '{descriptor.Name}' disconnected because the base connection was stopped.",
                username, password));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            diagnostics.Add(new DiagnosticEntry(
                DateTimeOffset.UtcNow, remote, "Rover", DiagnosticSeverity.Warning,
                $"Rover on '{descriptor.Name}' connection ended: {ex.Message}", username, password));
        }
        finally
        {
            subscribed?.Rovers.TryRemove(rover.Id, out _);
            rover.Dispose();
            registry.Remove(session.Id);
        }
    }

    private ConnectedBase? ResubscribeToNearest(RoverConnection rover, ConnectedBase? current, GnssPosition roverPosition)
    {
        // A disconnected base is immediately replaced by the nearest remaining base; hysteresis
        // only applies while the current base is still online.
        if (current is not null && !_bases.ContainsKey(current.MountPoint))
        {
            current = null;
        }

        var candidates = _bases.Values
            .Where(b => b.Position is not null)
            .Select(b => new BasePosition(b.MountPoint, b.Position!.Value.Latitude, b.Position!.Value.Longitude));
        var currentPosition = current?.Position is { } position
            ? new BasePosition(current.MountPoint, position.Latitude, position.Longitude)
            : null;
        var nearest = NearestBaseSelector.Select(roverPosition, candidates, currentPosition);
        if (nearest is null || !_bases.TryGetValue(nearest.MountPoint, out var next))
        {
            return current;
        }

        if (ReferenceEquals(next, current))
        {
            return current;
        }

        current?.Rovers.TryRemove(rover.Id, out _);
        next.Rovers[rover.Id] = rover;
        return next;
    }

    private static void ExtractLines(StringBuilder pending, List<string> lines)
    {
        var text = pending.ToString();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            lines.Add(text[start..i].TrimEnd('\r'));
            start = i + 1;
        }

        pending.Clear();
        if (start < text.Length)
        {
            pending.Append(text, start, text.Length - start);
        }

        if (pending.Length > 2048)
        {
            pending.Clear();
        }
    }

    private async Task<string> BuildSourcetableAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var mountPoints = await db.MountPoints.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct);
        return Sourcetable.Build(
            mountPoints
                .Where(m => _bases.ContainsKey(m.Name))
                .Select(m => new SourcetableRecord
                {
                    MountPoint = m.Name,
                    Identifier = m.Identifier,
                    Format = m.Format,
                    Latitude = m.Latitude,
                    Longitude = m.Longitude,
                    Country = m.Country,
                    Region = m.Region,
                    City = m.City,
                }));
    }

    /// <summary>Replaces control characters other than CR/LF/TAB so raw TLS/garbage bytes are readable in the panel.</summary>
    private static string Printable(string text)
    {
        const int maxLength = 4000;
        if (text.Length > maxLength)
        {
            text = text[..maxLength] + "… (truncated)";
        }

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            builder.Append(char.IsControl(ch) && ch is not ('\r' or '\n' or '\t') ? '·' : ch);
        }

        return builder.ToString();
    }

    private sealed class ConnectedBase : IDisposable
    {
        private readonly object _gate = new();
        private readonly Rtcm3StationPositionParser _stationParser = new();
        private readonly CancellationTokenSource _lifetime;
        private GnssPosition? _configuredPosition;
        private bool _useStreamPosition;
        private GnssPosition? _streamPosition;
        private GnssPosition? _position;
        private long _lastDataTicks;
        private string? _abortReason;

        public ConnectedBase(
            string mountPoint,
            GnssPosition? configuredPosition,
            bool useStreamPosition,
            string remote,
            CancellationToken stoppingToken)
        {
            MountPoint = mountPoint;
            Remote = remote;
            _configuredPosition = configuredPosition;
            _useStreamPosition = useStreamPosition;
            _position = useStreamPosition ? null : configuredPosition;
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        }

        public string MountPoint { get; }
        public string Remote { get; }
        public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.UtcNow;
        public Guid SessionId { get; set; }
        public ConcurrentDictionary<Guid, RoverConnection> Rovers { get; } = new();
        public CancellationToken Lifetime => _lifetime.Token;
        public string? AbortReason => Volatile.Read(ref _abortReason);

        public DateTimeOffset? LastDataAt
        {
            get
            {
                var ticks = Interlocked.Read(ref _lastDataTicks);
                return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
            }
        }

        public void MarkData() =>
            Interlocked.Exchange(ref _lastDataTicks, DateTimeOffset.UtcNow.UtcTicks);

        public void Abort(string reason)
        {
            Interlocked.CompareExchange(ref _abortReason, reason, null);
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void StopRovers()
        {
            foreach (var rover in Rovers.Values)
            {
                rover.Abort();
            }

            Rovers.Clear();
        }

        public void Dispose() => _lifetime.Dispose();

        public GnssPosition? Position
        {
            get
            {
                lock (_gate)
                {
                    return _position;
                }
            }
        }

        public void UpdateConfig(GnssPosition? configuredPosition, bool useStreamPosition)
        {
            lock (_gate)
            {
                _configuredPosition = configuredPosition;
                _useStreamPosition = useStreamPosition;
                _position = useStreamPosition ? _streamPosition : configuredPosition;
            }
        }

        /// <summary>Feeds stream bytes to the RTCM parser. Returns true when the displayed position changed.</summary>
        public bool ObserveStream(ReadOnlySpan<byte> data, out GnssPosition? position)
        {
            lock (_gate)
            {
                if (!_stationParser.TryAppend(data, out var parsed))
                {
                    position = _position;
                    return false;
                }

                _streamPosition = parsed;
                if (!_useStreamPosition)
                {
                    position = _position;
                    return false;
                }

                var changed = _position != parsed;
                _position = parsed;
                position = parsed;
                return changed;
            }
        }
    }

    private sealed class RoverConnection(Stream stream, NtripVersion version, CancellationToken stoppingToken)
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly CancellationTokenSource _lifetime =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        public Guid Id { get; } = Guid.NewGuid();
        public CancellationToken Lifetime => _lifetime.Token;

        public void Abort()
        {
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken baseToken)
        {
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(baseToken, Lifetime);
            sendCts.CancelAfter(RoverWriteTimeout);
            await _writeLock.WaitAsync(sendCts.Token);
            try
            {
                await NtripResponseWriter.WriteDataChunkAsync(stream, payload, version, sendCts.Token);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void Dispose() => _lifetime.Dispose();
    }
}
