using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;
using PlcSimulator.Options;
using PlcSimulator.Simulation;

namespace PlcSimulator;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 PLC 模擬（管理、背景發送），需先註冊 MQTT 連線管理與存檔</summary>
    public static IServiceCollection AddPlcSimulator(this IServiceCollection services, IConfiguration config)
    {
        services.AddIntervalOptions<PlcOptions>(config, "Plc", o => o.IntervalMs);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PlcManager>();
        services.AddSingleton<IBrokerUsage>(sp => sp.GetRequiredService<PlcManager>());
        services.AddHostedService<PlcPublishWorker>();
        return services;
    }
}
