using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Configurations;

/// <summary>三種設備共用的設定</summary>
internal abstract class SourceConfiguration<T>(string table) : IEntityTypeConfiguration<T> where T : SourceEntity
{
    public virtual void Configure(EntityTypeBuilder<T> e)
    {
        e.ToTable(table);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.TopicPrefix).HasMaxLength(TopicPath.MaxPrefixLength);
        e.HasOne<MqttBrokerEntity>().WithMany().HasForeignKey(x => x.BrokerId).OnDelete(DeleteBehavior.Restrict);

        // Topic 不可重複，null（系統預設連線）也視為相同
        e.HasIndex(x => new { x.BrokerId, x.TopicPrefix, x.Name }).IsUnique().AreNullsDistinct(false);
    }
}
