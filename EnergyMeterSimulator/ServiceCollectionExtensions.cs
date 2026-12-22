using EnergyMeterSimulator.Options;
using EnergyMeterSimulator.Persistence;
using EnergyMeterSimulator.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;

namespace EnergyMeterSimulator;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊電流環模擬（管理、存檔、背景發送），需先註冊 MQTT 連線管理</summary>
    public static IServiceCollection AddEnergyMeterSimulator(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<EnergyMeterOptions>(config.GetSection("CurrentLoop"));
        services.Configure<EnergyMeterStorageOptions>(config.GetSection("Storage"));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IEnergyMeterStore, JsonFileEnergyMeterStore>();
        services.AddSingleton<EnergyMeterManager>();
        services.AddSingleton<IBrokerUsage>(sp => sp.GetRequiredService<EnergyMeterManager>());
        services.AddHostedService<EnergyMeterPublishWorker>();
        return services;
    }
}
