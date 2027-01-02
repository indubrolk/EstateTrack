using EstateTrack.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace EstateTrack.Api.Data;

public sealed class EstateDbContext(DbContextOptions<EstateDbContext> options) : DbContext(options)
{
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<SessionEntity> Sessions => Set<SessionEntity>();
    public DbSet<WorkerEntity> Workers => Set<WorkerEntity>();
    public DbSet<AttendanceEntryEntity> Entries => Set<AttendanceEntryEntity>();
    public DbSet<WageSheetEntity> Sheets => Set<WageSheetEntity>();
    public DbSet<SettingEntity> Settings => Set<SettingEntity>();
    public DbSet<ActivityEntity> Activity => Set<ActivityEntity>();
    public DbSet<SyncEventEntity> Events => Set<SyncEventEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SessionEntity>()
            .HasOne(s => s.User)
            .WithMany()
            .HasForeignKey(s => s.Role)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<WorkerEntity>()
            .HasIndex(w => w.Sort);

        modelBuilder.Entity<AttendanceEntryEntity>()
            .HasKey(e => new { e.Date, e.WorkerId });

        modelBuilder.Entity<AttendanceEntryEntity>()
            .HasOne(e => e.Worker)
            .WithMany()
            .HasForeignKey(e => e.WorkerId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<WageSheetEntity>()
            .HasIndex(s => s.Sort);

        modelBuilder.Entity<ActivityEntity>()
            .HasIndex(a => a.Id)
            .IsUnique();

        modelBuilder.Entity<SyncEventEntity>()
            .HasIndex(e => e.EventId)
            .IsUnique();

        modelBuilder.Entity<SyncEventEntity>()
            .HasIndex(e => e.StreamId);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAppendOnlyEvents();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceAppendOnlyEvents();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceAppendOnlyEvents()
    {
        var mutated = ChangeTracker.Entries<SyncEventEntity>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (mutated)
        {
            throw new InvalidOperationException("Records are append-only");
        }
    }
}
