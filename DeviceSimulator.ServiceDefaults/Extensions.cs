using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Microsoft.Extensions.Hosting;

/// <summary>Aspire 的共用設定：OpenTelemetry（日誌、指標、追蹤）與健康檢查</summary>
public static class Extensions
{
    private const string HealthPath = "/health";
    private const string AlivePath = "/alive";

    /// <summary>Npgsql 內建的追蹤與計量名稱，不需要另外安裝套件</summary>
    private const string PostgresTelemetry = "Npgsql";

    /// <summary>本專案自訂的指標與追蹤，例：DeviceSimulator.Mqtt。新增時沿用這個開頭就會自動收集</summary>
    private const string SimulatorTelemetry = "DeviceSimulator.*";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        // 由 Aspire 啟動時會自動帶入此設定；沒有設定時（Docker、dotnet run）不啟用 OpenTelemetry
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) return builder;

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics
                .AddMeter(PostgresTelemetry, SimulatorTelemetry)
                .AddAspNetCoreInstrumentation()
                .AddRuntimeInstrumentation())
            .WithTracing(tracing => tracing
                .AddSource(builder.Environment.ApplicationName, PostgresTelemetry, SimulatorTelemetry)
                .AddAspNetCoreInstrumentation(options =>
                {
                    // 健康檢查會定期呼叫，不列入追蹤
                    options.Filter = context =>
                        !context.Request.Path.StartsWithSegments(HealthPath)
                        && !context.Request.Path.StartsWithSegments(AlivePath);
                    // 每個開啟的網頁每秒更新都會有一筆，會把其他追蹤淹沒
                    options.EnableAspNetCoreSignalRSupport = false;
                }))
            .UseOtlpExporter();

        return builder;
    }

    /// <summary>健康檢查端點，只在 Development 環境開放</summary>
    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return app;

        app.MapHealthChecks(HealthPath).AllowAnonymous();
        app.MapHealthChecks(AlivePath, new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") }).AllowAnonymous();
        return app;
    }
}
