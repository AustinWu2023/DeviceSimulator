using EnergyMeterSimulator.Options;
using EnergyMeterSimulator.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;

namespace EnergyMeterSimulator;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊電流環模擬（管理、背景發送），需先註冊 MQTT 連線管理與存檔</summary>
    public static IServiceCollection AddEnergyMeterSimulator(this IServiceCollection services, IConfiguration config)
    {
        services.AddIntervalOptions<EnergyMeterOptions>(config, "CurrentLoop", o => o.IntervalMs);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<EnergyMeterManager>();
        services.AddSingleton<IBrokerUsage>(sp => sp.GetRequiredService<EnergyMeterManager>());
        services.AddHostedService<EnergyMeterPublishWorker>();
        return services;
    }
}
