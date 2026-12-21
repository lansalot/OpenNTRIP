using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Web.Data;

namespace OpenNTRIP.Web.Services;

public enum MountPointAccess
{
    Granted,
    NotFound,
    Unauthorized,
}

public sealed record MountPointDescriptor(
    int Id,
    string Name,
    bool SelectNearestBase,
    double? Latitude,
    double? Longitude);

/// <summary>Result of mount point lookup and password check. <see cref="Message"/> is written for the diagnostic panel.</summary>
public sealed record MountPointAuthResult(MountPointAccess Access, MountPointDescriptor? MountPoint, string Message);

public sealed class MountPointAuthenticator(IDbContextFactory<CasterDbContext> dbFactory)
{
    /// <summary>
    /// Resolves the mount point, then checks the supplied password against the mount point's own
    /// hash, falling back to <see cref="CasterSettings.DefaultPasswordHash"/>. Username is not checked.
    /// Failure messages embed the received password on purpose so operators can spot typos in the diagnostic panel.
    /// </summary>
    public async Task<MountPointAuthResult> AuthenticateAsync(
        string mountPointName,
        string? password,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.MountPoints.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Name == mountPointName, cancellationToken);
        if (entity is null)
        {
            var registered = await db.MountPoints.AsNoTracking()
                .Select(m => m.Name)
                .ToListAsync(cancellationToken);
            var caseMatch = registered.FirstOrDefault(n => string.Equals(n, mountPointName, StringComparison.OrdinalIgnoreCase));
            var message = caseMatch is not null
                ? $"Mount point '{mountPointName}' not found. Mount point names are case-sensitive; did you mean '{caseMatch}'?"
                : registered.Count == 0
                    ? $"Mount point '{mountPointName}' not found. No mount points are registered yet."
                    : $"Mount point '{mountPointName}' not found. Registered mount points: {string.Join(", ", registered.Order(StringComparer.Ordinal))}.";
            return new MountPointAuthResult(MountPointAccess.NotFound, null, message);
        }

        var ownHash = entity.PasswordHash;
        var globalHash = ownHash is null
            ? (await db.Settings.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == CasterSettings.SingletonId, cancellationToken))?.DefaultPasswordHash
            : null;

        if (ownHash is null && globalHash is null)
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Mount point '{entity.Name}' has no password of its own and no global default password is configured, so no password can be accepted.");
        }

        if (string.IsNullOrEmpty(password))
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Mount point '{entity.Name}' requires a password, but no usable Basic password was received.");
        }

        var source = ownHash is not null ? "the password set on the mount point" : "the global default password";
        var hash = ownHash ?? globalHash;
        if (!MountPointPasswords.Verify(hash, password))
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Received password '{password}' does not match {source} for mount point '{entity.Name}'.");
        }

        var descriptor = new MountPointDescriptor(entity.Id, entity.Name, entity.SelectNearestBase, entity.Latitude, entity.Longitude);
        return new MountPointAuthResult(
            MountPointAccess.Granted,
            descriptor,
            $"Password '{password}' matched {source} for mount point '{entity.Name}'.");
    }
}
