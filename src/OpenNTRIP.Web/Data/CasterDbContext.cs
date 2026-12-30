using Microsoft.EntityFrameworkCore;

namespace OpenNTRIP.Web.Data;

public sealed class CasterDbContext(DbContextOptions<CasterDbContext> options) : DbContext(options)
{
    public DbSet<MountPoint> MountPoints => Set<MountPoint>();
    public DbSet<BlockedTarget> BlockedTargets => Set<BlockedTarget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MountPoint>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Name).IsRequired().HasMaxLength(64);
            entity.HasIndex(m => m.Name).IsUnique();
        });

        modelBuilder.Entity<BlockedTarget>(entity =>
        {
            entity.HasKey(b => b.Id);
            entity.Property(b => b.Target).IsRequired().HasMaxLength(64);
            entity.Property(b => b.Asn).HasMaxLength(32);
            entity.Property(b => b.AsnName).HasMaxLength(256);
            entity.Property(b => b.Reason).IsRequired().HasMaxLength(1000);
            entity.HasIndex(b => b.Target).IsUnique();
        });
    }
}
