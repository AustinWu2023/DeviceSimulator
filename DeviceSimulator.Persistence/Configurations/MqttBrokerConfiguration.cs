using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Configurations;

internal sealed class MqttBrokerConfiguration : IEntityTypeConfiguration<MqttBrokerEntity>
{
    public void Configure(EntityTypeBuilder<MqttBrokerEntity> e)
    {
        e.ToTable("mqtt_brokers", t => t.HasCheckConstraint("ck_mqtt_brokers_port", "port BETWEEN 1 AND 65535"));
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Name).HasMaxLength(Broker.MaxNameLength);
        e.Property(x => x.NameKey).HasMaxLength(Broker.MaxNameLength).HasComputedColumnSql("lower(name)", stored: true);
        e.HasIndex(x => x.NameKey).IsUnique();
        e.Property(x => x.Host).HasMaxLength(Broker.MaxHostLength);
        e.Property(x => x.Username).HasMaxLength(Broker.MaxUsernameLength);
        e.Property(x => x.DefaultTopicPrefix).HasMaxLength(TopicPath.MaxPrefixLength);
    }
}
