using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MqttBrokerManagement;

namespace DeviceSimulator.Telemetry;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊設備數據的記錄與查詢，沒有設定 InfluxDB 時不記錄。
    /// 必須在各模擬模組之前呼叫，關閉網站時才能寫完最後的資料。
    /// </summary>
    public static IServiceCollection AddDeviceTelemetry(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection(InfluxOptions.Section);
        var url = section[nameof(InfluxOptions.Url)];
        if (string.IsNullOrWhiteSpace(url)) return services.AddSingleton<ITelemetryQuery, DisabledTelemetryQuery>();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{InfluxOptions.Section}:Url 不正確，格式例：http://localhost:8181");

        services.Configure<InfluxOptions>(section);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<InfluxStore>();
        services.AddSingleton<ITelemetryStore>(sp => sp.GetRequiredService<InfluxStore>());
        services.AddSingleton<ITelemetryQuery>(sp => sp.GetRequiredService<InfluxStore>());
        services.AddSingleton<TelemetryQueue>();
        services.AddSingleton<ITelemetrySink>(sp => sp.GetRequiredService<TelemetryQueue>());
        services.AddHostedService<TelemetryWriter>();
        return services;
    }
}
