using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MqttBrokerManagement;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 MQTT 連線管理，由所有模擬模組共用，需另外註冊存檔</summary>
    public static IServiceCollection AddMqttBrokerManagement(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<MqttSettings>(config.GetSection("MQTT"));

        services.AddSingleton<MqttBrokerManager>();
        services.AddSingleton<BrokerUsage>();
        services.AddSingleton<TopicRegistry>();
        services.AddSingleton<ITelemetrySink, NullTelemetrySink>(); // 有設定儲存位置時由後面的註冊取代
        return services;
    }
}
