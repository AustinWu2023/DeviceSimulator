using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace SimulatorWeb.Tests;

/// <summary>指標與追蹤依名稱收集，名稱對不上時儀表板會看不到資料但不會出錯</summary>
public sealed class ObservabilityTests
{
    [Theory]
    [InlineData("DeviceSimulator.Mqtt", true)]
    [InlineData("DeviceSimulator.Telemetry", true)]
    [InlineData("DeviceSimulator.Assistant", true)]
    [InlineData("Microsoft.AspNetCore.SignalR.Server", false, false)] // 網頁每秒更新，會淹沒其他追蹤
    [InlineData("Other", false)]
    public void Simulator_telemetry_is_collected(string name, bool collected, bool checkMeter = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:1";
        // 結束時不等待送出，這裡沒有接收端
        builder.Configuration["OTEL_EXPORTER_OTLP_TIMEOUT"] = "100";
        builder.AddServiceDefaults();
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<MeterProvider>();
        _ = host.Services.GetRequiredService<TracerProvider>();

        using var meter = new Meter(name);
        using var source = new ActivitySource(name);

        if (checkMeter) Assert.Equal(collected, meter.CreateCounter<long>("test").Enabled);
        Assert.Equal(collected, source.HasListeners());
    }
}
