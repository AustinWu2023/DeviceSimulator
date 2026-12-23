using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class PlcConfiguration() : SourceConfiguration<PlcEntity>("plcs")
{
    public override void Configure(EntityTypeBuilder<PlcEntity> e)
    {
        base.Configure(e);
        e.Property(x => x.Category).HasConversion<string>().HasMaxLength(30);
        e.HasMany(x => x.Tags).WithOne().HasForeignKey(x => x.PlcId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Cnc).WithOne().HasForeignKey<CncStateEntity>(x => x.PlcId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PlcTagConfiguration : IEntityTypeConfiguration<PlcTagEntity>
{
    public void Configure(EntityTypeBuilder<PlcTagEntity> e)
    {
        e.ToTable("plc_tags");
        e.Property(x => x.Name).HasMaxLength(PlcTagRules.MaxNameLength);
        e.Property(x => x.Address).HasMaxLength(PlcTagRules.MaxAddressLength);
        e.Property(x => x.DataType).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.InitialValue).HasMaxLength(PlcTagRules.MaxTextLength);
        e.Property(x => x.CurrentValue).HasMaxLength(PlcTagRules.MaxTextLength);
        e.Property(x => x.Signal).HasConversion<string>().HasMaxLength(30);
        e.HasIndex(x => new { x.PlcId, x.Name }).IsUnique();
    }
}

internal sealed class CncStateConfiguration : IEntityTypeConfiguration<CncStateEntity>
{
    public void Configure(EntityTypeBuilder<CncStateEntity> e)
    {
        e.ToTable("cnc_states");
        e.HasKey(x => x.PlcId);
        e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.AlarmCode).HasMaxLength(30);
    }
}
