using DeviceSimulator.Persistence.Entities;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceSimulator.Persistence;

public sealed class SimulatorDbContext(DbContextOptions<SimulatorDbContext> options) : DbContext(options)
{
    public DbSet<MqttBrokerEntity> Brokers => Set<MqttBrokerEntity>();
    public DbSet<ItriDeviceEntity> ItriDevices => Set<ItriDeviceEntity>();
    public DbSet<EnergyMeterEntity> EnergyMeters => Set<EnergyMeterEntity>();
    public DbSet<PlcEntity> Plcs => Set<PlcEntity>();
    public DbSet<ProductionRunEntity> ProductionRuns => Set<ProductionRunEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<SeedHistoryEntity> SeedHistories => Set<SeedHistoryEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SimulatorDbContext).Assembly);

    // 同步與非同步的 SaveChanges 最後都會呼叫這兩個方法

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        MarkUpdated();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        MarkUpdated();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    /// <summary>自動填入最後存檔時間；PLC 的點位或 CNC 狀態改變也算 PLC 有改變</summary>
    private void MarkUpdated()
    {
        var now = DateTimeOffset.UtcNow;
        var changedPlcs = ChangeTracker.Entries()
            .Where(e => e.State is not EntityState.Unchanged && e.Entity is (PlcTagEntity or CncStateEntity))
            .Select(e => (Guid)e.Property(nameof(PlcTagEntity.PlcId)).OriginalValue!)
            .ToHashSet();

        foreach (var e in ChangeTracker.Entries<BaseEntity>().ToList())
            if (e.State is EntityState.Added or EntityState.Modified || changedPlcs.Contains(e.Entity.Id))
                e.Entity.MarkUpdated(now);
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) => options
        // 存檔在 Manager 的鎖內執行，資料庫沒有回應時不可等太久
        .UseNpgsql(connectionString, npgsql => npgsql.CommandTimeout(5))
        .UseSnakeCaseNamingConvention();
}

/// <summary>只給 dotnet ef 產生 Migration 使用，不會真的連線</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SimulatorDbContext>
{
    public SimulatorDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SimulatorDbContext>();
        SimulatorDbContext.Configure(options, "Host=localhost;Database=device_simulator");
        return new SimulatorDbContext(options.Options);
    }
}
