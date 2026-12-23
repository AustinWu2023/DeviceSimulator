using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class ProductionRunConfiguration : IEntityTypeConfiguration<ProductionRunEntity>
{
    public void Configure(EntityTypeBuilder<ProductionRunEntity> e)
    {
        e.ToTable("production_runs");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.SourceType).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.SourceName).HasMaxLength(100);
        e.Property(x => x.Program).HasMaxLength(50);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.EndReason).HasConversion<string>().HasMaxLength(20);
        e.HasMany(x => x.Events).WithOne().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);

        // 一台設備同時只能有一筆進行中的紀錄
        e.HasIndex(x => x.SourceId).IsUnique().HasFilter("ended_at IS NULL");
        e.HasIndex(x => new { x.SourceId, x.StartedAt }).IsDescending(false, true);
        e.HasIndex(x => x.StartedAt).IsDescending();
    }
}

internal sealed class ProductionRunEventConfiguration : IEntityTypeConfiguration<ProductionRunEventEntity>
{
    public void Configure(EntityTypeBuilder<ProductionRunEventEntity> e)
    {
        e.ToTable("production_run_events");
        e.HasKey(x => new { x.RunId, x.Sequence });
        e.Property(x => x.Sequence).ValueGeneratedNever();
        e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Reason).HasConversion<string>().HasMaxLength(30);
        e.Property(x => x.AlarmCode).HasMaxLength(30);
        e.Property(x => x.Message).HasMaxLength(200);
    }
}
