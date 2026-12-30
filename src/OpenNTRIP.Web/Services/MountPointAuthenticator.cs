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
    double? Longitude,
    bool UseStreamPosition);

/// <summary>Result of mount point lookup and password check. <see cref="Message"/> is written for the diagnostic panel.</summary>
public sealed record MountPointAuthResult(MountPointAccess Access, MountPointDescriptor? MountPoint, string Message);

public sealed class MountPointAuthenticator(IDbContextFactory<CasterDbContext> dbFactory)
{
    /// <summary>
    /// Resolves the mount point. When <paramref name="requirePassword"/> is true (base publishing,
    /// POST/SOURCE) the supplied password is checked against the mount point's own hash; otherwise
    /// (rover pulls, GET) any credentials or none are accepted. Username is never checked.
    /// Failure messages embed the received password on purpose so operators can spot typos in the diagnostic panel.
    /// </summary>
    public async Task<MountPointAuthResult> AuthenticateAsync(
        string mountPointName,
        string? password,
        bool requirePassword,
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

        var descriptor = new MountPointDescriptor(
            entity.Id, entity.Name, entity.SelectNearestBase, entity.Latitude, entity.Longitude, entity.UseStreamPosition);

        if (!requirePassword)
        {
            return new MountPointAuthResult(
                MountPointAccess.Granted,
                descriptor,
                $"Rover pull on mount point '{entity.Name}' accepted without a password check (passwords are only required for publishing bases).");
        }

        var ownHash = entity.PasswordHash;
        if (ownHash is null)
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Mount point '{entity.Name}' has no password set, so no password can be accepted. Delete and re-register it with a password.");
        }

        if (string.IsNullOrEmpty(password))
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Mount point '{entity.Name}' requires a password, but no usable Basic password was received.");
        }

        const string source = "the password set on the mount point";
        if (!MountPointPasswords.Verify(ownHash, password))
        {
            return new MountPointAuthResult(
                MountPointAccess.Unauthorized,
                null,
                $"Received password '{password}' does not match {source} for mount point '{entity.Name}'.");
        }

        return new MountPointAuthResult(
            MountPointAccess.Granted,
            descriptor,
            $"Password '{password}' matched {source} for mount point '{entity.Name}'.");
    }
}
