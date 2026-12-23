using DeviceSimulator.Persistence.Accounts;
using DeviceSimulator.Persistence.Entities;
using DeviceSimulator.Persistence.Seeding;
using DeviceSimulator.Persistence.Stores;
using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using Npgsql;
using PlcSimulator.Models;

namespace DeviceSimulator.Persistence;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊資料庫存檔，供 MQTT 連線管理與各模擬模組使用</summary>
    public static IServiceCollection AddSimulatorPersistence(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<DatabaseOptions>(config.GetSection("Database"));
        services.Configure<StorageOptions>(config.GetSection("Storage"));
        services.TryAddSingleton(TimeProvider.System);

        services.AddDbContextFactory<SimulatorDbContext>((sp, options) =>
            SimulatorDbContext.Configure(options, ConnectionString(sp.GetRequiredService<IConfiguration>())));

        services.AddDataProtection().SetApplicationName("DeviceSimulator");
        services.AddOptions<KeyManagementOptions>().Configure<IOptions<StorageOptions>, IHostEnvironment, ILoggerFactory>(
            (keys, storage, env, loggers) => keys.XmlRepository = new FileSystemXmlRepository(
                Directory.CreateDirectory(Path.Combine(env.ContentRootPath, storage.Value.KeysDirectory)), loggers));
        services.AddSingleton<PasswordProtector>();

        services.AddSingleton<IDefinitionStore<BrokerDefinition>, BrokerStore>();
        services.AddSingleton<IDefinitionStore<DeviceDefinition>, ItriDeviceStore>();
        services.AddSingleton<IDefinitionStore<EnergyMeterDefinition>, EnergyMeterStore>();
        services.AddSingleton<IDefinitionStore<PlcDefinition>, PlcStore>();

        services.AddSingleton<ProductionRunStore>();
        services.AddSingleton<IProductionRunStore>(sp => sp.GetRequiredService<ProductionRunStore>());
        services.AddSingleton<IProductionRunQuery>(sp => sp.GetRequiredService<ProductionRunStore>());

        services.Configure<AccountOptions>(config.GetSection("Auth"));
        services.AddSingleton<IPasswordHasher<UserEntity>, PasswordHasher<UserEntity>>();
        services.AddSingleton<UserManager>();
        services.AddSingleton<AccountSeeder>();

        services.AddSingleton<JsonImporter>();
        services.AddSingleton<DatabaseInitializer>();
        return services;
    }

    /// <summary>準備資料庫，必須在網站啟動前完成，各 Manager 才能載入設備與帳號</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await services.GetRequiredService<DatabaseInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<UserManager>().LoadAsync(ct);
    }

    private static string ConnectionString(IConfiguration config)
    {
        var text = config.GetConnectionString(DatabaseOptions.ConnectionName);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException(
                $"沒有設定資料庫連線。請設定環境變數 ConnectionStrings__{DatabaseOptions.ConnectionName}，或參考 docs/development.md");
        return new NpgsqlConnectionStringBuilder(text) { Timeout = 5 }.ConnectionString; // 連線逾時（秒），理由同 CommandTimeout
    }
}
