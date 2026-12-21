using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Core.Casting;
using OpenNTRIP.Core.Ntrip;
using OpenNTRIP.Web.Data;

namespace OpenNTRIP.Web.Services;

/// <summary>
/// Owns the raw TCP listener for the NTRIP protocol (default port 2101). Deliberately separate from the
/// ASP.NET Core HTTP pipeline: NTRIP connections are long-lived byte streams, not HTTP request/response.
/// </summary>
public sealed class NtripCasterService(
    IDbContextFactory<CasterDbContext> dbFactory,
    MountPointAuthenticator authenticator,
    CasterRegistry registry,
    IConfiguration configuration,
    ILogger<NtripCasterService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, ConnectedBase> _bases = new(StringComparer.Ordinal);
    private readonly int _port = configuration.GetValue("Ntrip:Port", 2101);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listener = new TcpListener(IPAddress.IPv6Any, _port);
        listener.Server.DualMode = true;
        listener.Start();
        logger.LogInformation("NTRIP caster listening on TCP port {Port}", _port);

        try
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
        finally
        {
            listener.Stop();
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken stoppingToken)
    {
        using (client)
        {
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var read = await NtripRequestParser.ReadAsync(stream, stoppingToken);
                if (read is null)
                {
                    return;
                }

                await RouteAsync(read.Request, read.Leftover, stream, remote, stoppingToken);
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
            }
        }
    }

    private async Task RouteAsync(NtripRequest request, byte[] leftover, Stream stream, string remote, CancellationToken ct)
    {
        if (request.IsSourcetableRequest)
        {
            var table = await BuildSourcetableAsync(ct);
            await NtripResponseWriter.WriteSourcetableAsync(stream, table, request.Version, ct);
            return;
        }

        NtripRequestParser.TryGetBasicPassword(request, out var password);
        var (access, descriptor) = await authenticator.AuthenticateAsync(request.MountPoint, password, ct);
        switch (access)
        {
            case MountPointAccess.NotFound:
                await NtripResponseWriter.WriteNotFoundAsync(stream, request.Version, ct);
                return;
            case MountPointAccess.Unauthorized:
                await NtripResponseWriter.WriteUnauthorizedAsync(stream, request.Version, ct);
                return;
        }

        if (request.IsBasePush)
        {
            if (descriptor!.SelectNearestBase)
            {
                // Virtual mount points only relay; they never accept a base push.
                await NtripResponseWriter.WriteServiceUnavailableAsync(stream, request.Version, ct);
                return;
            }

            await HandleBaseAsync(descriptor, request.Version, leftover, stream, remote, ct);
        }
        else
        {
            await HandleRoverAsync(descriptor!, request.Version, stream, remote, ct);
        }
    }

    /// <summary>
    /// Base push (POST). Reads raw bytes and re-broadcasts them to every rover subscribed to this
    /// mount point. Base payloads are not de-chunked: NTRIP v2 chunk framing from the base is relayed as data.
    /// </summary>
    private async Task HandleBaseAsync(
        MountPointDescriptor descriptor,
        NtripVersion version,
        byte[] leftover,
        Stream stream,
        string remote,
        CancellationToken ct)
    {
        var position = descriptor.Latitude is { } latitude && descriptor.Longitude is { } longitude
            ? new GnssPosition(latitude, longitude)
            : (GnssPosition?)null;
        var connection = new ConnectedBase(descriptor.Name, position);

        if (!_bases.TryAdd(descriptor.Name, connection))
        {
            await NtripResponseWriter.WriteServiceUnavailableAsync(stream, version, ct);
            return;
        }

        var session = registry.Add(CasterRole.Base, descriptor.Name, remote);
        try
        {
            await NtripResponseWriter.WriteBasePushAcceptedAsync(stream, version, ct);
            if (leftover.Length > 0)
            {
                await BroadcastAsync(connection, leftover, ct);
            }

            var buffer = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                {
                    break;
                }

                await BroadcastAsync(connection, buffer.AsMemory(0, read), ct);
            }
        }
        finally
        {
            _bases.TryRemove(descriptor.Name, out _);
            registry.Remove(session.Id);
        }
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
        NtripVersion version,
        Stream stream,
        string remote,
        CancellationToken ct)
    {
        ConnectedBase? subscribed = null;
        if (!descriptor.SelectNearestBase && !_bases.TryGetValue(descriptor.Name, out subscribed))
        {
            await NtripResponseWriter.WriteServiceUnavailableAsync(stream, version, ct);
            return;
        }

        var session = registry.Add(CasterRole.Rover, descriptor.Name, remote);
        var rover = new RoverConnection(stream, version);
        subscribed?.Rovers[rover.Id] = rover;

        try
        {
            await NtripResponseWriter.WriteDataStreamStartAsync(stream, version, ct);

            var buffer = new byte[1024];
            var pending = new StringBuilder();
            var lines = new List<string>(4);
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                {
                    break;
                }

                if (!descriptor.SelectNearestBase)
                {
                    // Fixed mount point: rover uploads are not used.
                    continue;
                }

                pending.Append(Encoding.ASCII.GetString(buffer, 0, read));
                ExtractLines(pending, lines);
                foreach (var line in lines)
                {
                    if (!GgaParser.TryParse(line, out var position))
                    {
                        continue;
                    }

                    registry.UpdatePosition(session.Id, position);
                    subscribed = ResubscribeToNearest(rover, subscribed, position);
                }

                lines.Clear();
            }
        }
        finally
        {
            subscribed?.Rovers.TryRemove(rover.Id, out _);
            registry.Remove(session.Id);
        }
    }

    private ConnectedBase? ResubscribeToNearest(RoverConnection rover, ConnectedBase? current, GnssPosition roverPosition)
    {
        var candidates = _bases.Values
            .Where(b => b.Position is not null)
            .Select(b => new BasePosition(b.MountPoint, b.Position!.Value.Latitude, b.Position!.Value.Longitude));
        var nearest = NearestBaseSelector.Select(roverPosition, candidates);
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
        return Sourcetable.Build(mountPoints.Select(m => new SourcetableRecord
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

    private sealed class ConnectedBase(string mountPoint, GnssPosition? position)
    {
        public string MountPoint { get; } = mountPoint;
        public GnssPosition? Position { get; } = position;
        public ConcurrentDictionary<Guid, RoverConnection> Rovers { get; } = new();
    }

    private sealed class RoverConnection(Stream stream, NtripVersion version)
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public Guid Id { get; } = Guid.NewGuid();

        public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            await _writeLock.WaitAsync(ct);
            try
            {
                await NtripResponseWriter.WriteDataChunkAsync(stream, payload, version, ct);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }
}
