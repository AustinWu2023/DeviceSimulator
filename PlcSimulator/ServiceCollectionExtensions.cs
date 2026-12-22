using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;
using PlcSimulator.Options;
using PlcSimulator.Persistence;
using PlcSimulator.Simulation;

namespace PlcSimulator;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 PLC 模擬（管理、存檔、背景發送），需先註冊 MQTT 連線管理</summary>
    public static IServiceCollection AddPlcSimulator(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<PlcOptions>(config.GetSection("Plc"));
        services.Configure<PlcStorageOptions>(config.GetSection("Storage"));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IPlcStore, JsonFilePlcStore>();
        services.AddSingleton<PlcManager>();
        services.AddSingleton<IBrokerUsage>(sp => sp.GetRequiredService<PlcManager>());
        services.AddHostedService<PlcPublishWorker>();
        return services;
    }
}
