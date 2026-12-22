using ItriCncSimulator.Options;
using ItriCncSimulator.Persistence;
using ItriCncSimulator.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;

namespace ItriCncSimulator;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊工研院 CNC 模擬（設備管理、存檔、背景發送），需先註冊 MQTT 連線管理</summary>
    public static IServiceCollection AddItriCncSimulator(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<WorkerOptions>(config.GetSection("Worker"));
        services.Configure<StorageOptions>(config.GetSection("Storage"));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IDeviceStore, JsonFolderDeviceStore>();
        services.AddSingleton<IMachineSignals, RandomMachineSignals>(); // 換成其他實作即可改變數值的產生方式
        services.AddSingleton<DeviceManager>();
        services.AddSingleton<IBrokerUsage>(sp => sp.GetRequiredService<DeviceManager>());
        services.AddHostedService<ItriPublishWorker>();
        return services;
    }
}
