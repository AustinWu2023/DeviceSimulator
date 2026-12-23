using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class EnergyMeterConfiguration() : SourceConfiguration<EnergyMeterEntity>("energy_meters")
{
    public override void Configure(EntityTypeBuilder<EnergyMeterEntity> e)
    {
        base.Configure(e);
        e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
    }
}
