using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MqttBrokerManagement;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 MQTT 連線管理，由所有模擬模組共用，需另外註冊存檔</summary>
    public static IServiceCollection AddMqttBrokerManagement(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<MqttSettings>().Bind(config.GetSection(MqttSettings.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<MqttSettings>, MqttSettingsValidator>();

        services.AddSingleton<MqttBrokerManager>();
        services.AddSingleton<BrokerUsage>();
        services.AddSingleton<TopicRegistry>();
        services.AddSingleton<ITelemetrySink, NullTelemetrySink>(); // 有設定儲存位置時由後面的註冊取代
        return services;
    }

    /// <summary>註冊模組的設定，並在啟動時檢查預設的發送間隔（各區段的 IntervalMs）</summary>
    public static IServiceCollection AddIntervalOptions<TOptions>(
        this IServiceCollection services, IConfiguration config, string section, Func<TOptions, int> intervalMs) where TOptions : class
    {
        services.AddOptions<TOptions>().Bind(config.GetSection(section))
            .Validate(o => PublishInterval.GetValidationError(intervalMs(o)) is null,
                $"設定 {section}:IntervalMs 不正確：需介於 {PublishInterval.MinMs} 到 {PublishInterval.MaxMs} 毫秒")
            .ValidateOnStart();
        return services;
    }
}
