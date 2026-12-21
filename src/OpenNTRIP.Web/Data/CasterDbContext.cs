using Microsoft.EntityFrameworkCore;

namespace OpenNTRIP.Web.Data;

public sealed class CasterDbContext(DbContextOptions<CasterDbContext> options) : DbContext(options)
{
    public DbSet<MountPoint> MountPoints => Set<MountPoint>();

    public DbSet<CasterSettings> Settings => Set<CasterSettings>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MountPoint>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Name).IsRequired().HasMaxLength(64);
            entity.HasIndex(m => m.Name).IsUnique();
        });

        modelBuilder.Entity<CasterSettings>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.HasData(new CasterSettings { Id = CasterSettings.SingletonId });
        });
    }
}
