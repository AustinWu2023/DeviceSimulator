using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MqttBrokerManagement;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 MQTT 連線管理，由所有模擬模組共用</summary>
    public static IServiceCollection AddMqttBrokerManagement(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<MqttSettings>(config.GetSection("MQTT"));
        services.Configure<BrokerStorageOptions>(config.GetSection("Storage"));

        services.AddSingleton<IBrokerStore, JsonFileBrokerStore>();
        services.AddSingleton<MqttBrokerManager>();
        services.AddSingleton<BrokerUsage>();
        services.AddSingleton<TopicRegistry>();
        return services;
    }
}
