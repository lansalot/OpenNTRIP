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

public sealed class MountPointAuthenticator(IDbContextFactory<CasterDbContext> dbFactory)
{
    /// <summary>
    /// Resolves the mount point, then checks the supplied password against the mount point's own
    /// hash, falling back to <see cref="CasterSettings.DefaultPasswordHash"/>. Username is not checked.
    /// </summary>
    public async Task<(MountPointAccess Access, MountPointDescriptor? MountPoint)> AuthenticateAsync(
        string mountPointName,
        string? password,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.MountPoints.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Name == mountPointName, cancellationToken);
        if (entity is null)
        {
            return (MountPointAccess.NotFound, null);
        }

        var hash = entity.PasswordHash
            ?? (await db.Settings.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == CasterSettings.SingletonId, cancellationToken))?.DefaultPasswordHash;

        if (!MountPointPasswords.Verify(hash, password))
        {
            return (MountPointAccess.Unauthorized, null);
        }

        return (
            MountPointAccess.Granted,
            new MountPointDescriptor(entity.Id, entity.Name, entity.SelectNearestBase, entity.Latitude, entity.Longitude));
    }
}
