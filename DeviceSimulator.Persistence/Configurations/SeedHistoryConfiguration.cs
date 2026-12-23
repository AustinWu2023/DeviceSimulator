using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class SeedHistoryConfiguration : IEntityTypeConfiguration<SeedHistoryEntity>
{
    public void Configure(EntityTypeBuilder<SeedHistoryEntity> e)
    {
        e.ToTable("seed_histories");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(100);
    }
}
