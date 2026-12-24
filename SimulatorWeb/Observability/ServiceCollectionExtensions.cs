using DeviceSimulator.Telemetry;
using EnergyMeterSimulator.Simulation;
using ItriCncSimulator.Simulation;
using MqttBrokerManagement;
using PlcSimulator.Simulation;

namespace SimulatorWeb.Observability;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊內容記錄的設定。有開啟時才包裝查詢介面，所以必須在它們註冊之後呼叫</summary>
    public static IServiceCollection AddContentCapture(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        var capture = ContentCapture.From(config, environment);
        services.AddSingleton(capture);
        if (!capture.Enabled) return services;

        Wrap<ITelemetryQuery>(services, (inner, sp) => new TracedTelemetryQuery(inner, id => NameOf(sp, id)));
        Wrap<IProductionRunQuery>(services, (inner, sp) => new TracedProductionRunQuery(inner, id => NameOf(sp, id)));
        return services;
    }

    /// <summary>開啟時才加入 API 內容的記錄。必須在比對路由與權限檢查之後</summary>
    public static WebApplication UseContentCapture(this WebApplication app)
    {
        var capture = app.Services.GetRequiredService<ContentCapture>();
        if (capture.IgnoredReason is { } reason)
            app.Logger.LogWarning("[Observability] 沒有開啟內容記錄：{Reason}", reason);
        if (!capture.Enabled) return app;

        app.Logger.LogWarning("[Observability] 已開啟內容記錄：追蹤會包含 AI 助理的對話與 API 的內容，只供本機開發使用");
        app.UseMiddleware<ApiContentMiddleware>();
        return app;
    }

    private static void Wrap<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap) where T : class
    {
        var original = services.Last(s => s.ServiceType == typeof(T));
        services.Remove(original);
        services.AddSingleton(sp => wrap((T)(original.ImplementationFactory?.Invoke(sp)
            ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)), sp));
    }

    private static string? NameOf(IServiceProvider sp, Guid id) =>
        sp.GetRequiredService<DeviceManager>().Get(id)?.Name
        ?? sp.GetRequiredService<PlcManager>().Get(id)?.Settings.Name
        ?? sp.GetRequiredService<EnergyMeterManager>().Get(id)?.Settings.Name;
}
