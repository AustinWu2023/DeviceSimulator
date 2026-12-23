using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class ItriDeviceConfiguration() : SourceConfiguration<ItriDeviceEntity>("itri_devices")
{
    public override void Configure(EntityTypeBuilder<ItriDeviceEntity> e)
    {
        base.Configure(e);
        e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Program).HasMaxLength(50);
        e.Property(x => x.ActiveAlarmCode).HasMaxLength(20);
        e.HasMany(x => x.AlarmLogs).WithOne().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ItriAlarmLogConfiguration : IEntityTypeConfiguration<ItriAlarmLogEntity>
{
    public void Configure(EntityTypeBuilder<ItriAlarmLogEntity> e)
    {
        e.ToTable("itri_alarm_logs");
        e.Property(x => x.AlarmCode).HasMaxLength(20);
        e.Property(x => x.Level).HasConversion<string>().HasMaxLength(10);
        e.Property(x => x.Message).HasMaxLength(200);
        e.HasIndex(x => new { x.DeviceId, x.RaisedAt }).IsDescending(false, true);
    }
}
