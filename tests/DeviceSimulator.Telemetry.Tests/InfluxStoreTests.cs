using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using ItriCncSimulator.Models;
using ItriCncSimulator.Models.ITRI;
using ItriCncSimulator.Simulation;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Telemetry.Tests;

/// <summary>用完即丟的 InfluxDB 3，資料只在記憶體</summary>
public sealed class InfluxServer : IAsyncLifetime
{
    private readonly IContainer _container = new ContainerBuilder("influxdb:3.12.4-core")
        .WithCommand("influxdb3", "serve", "--node-id=test", "--object-store=memory", "--without-auth")
        .WithPortBinding(8181, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8181).ForPath("/health")))
        .Build();

    public string Url => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(8181)}";

    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

public sealed class InfluxStoreTests(InfluxServer server) : IClassFixture<InfluxServer>, IAsyncLifetime
{
    // 免費版最多 5 個資料庫，所以共用一個，用設備 Id 區分各個測試
    private readonly InfluxStore _store = NewStore(server.Url);
    private readonly Guid _id = Guid.NewGuid();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow.AddMinutes(-10);

    private static InfluxStore NewStore(string url) => new(Options.Create(new InfluxOptions { Url = url, Token = "t", Database = "test" }));

    public Task InitializeAsync() => _store.PrepareAsync(default);

    public Task DisposeAsync()
    {
        _store.Dispose();
        return Task.CompletedTask;
    }

    private Task Write(PublishJob job, double seconds = 0) => _store.WriteAsync(
        [.. job.GetTelemetry().Select(r => new TelemetryEntry(_now.AddSeconds(seconds), job.SourceId, true, r))], default);

    private Task<TelemetrySeries> Series(string key, double fromSeconds = -60, double toSeconds = 60) =>
        _store.GetSeriesAsync(_id, TelemetryMetric.Find(key)!, _now.AddSeconds(fromSeconds), _now.AddSeconds(toSeconds), default);

    private EnergyMeterPublishJob Meter(double current) =>
        new(_id, Guid.Empty, "t", "電錶 A,=1", new FinderPayload("", 220, current, 1500, 0.9, 12.5, 60));

    private PlcPublishJob Plc(params PlcTagValue[] tags) => new(_id, Guid.Empty, "t", "plc", new PlcPayload("", true, tags));

    [Fact]
    public async Task Preparing_an_existing_database_does_nothing() => await _store.PrepareAsync(default);

    [Fact]
    public async Task Every_itri_and_meter_metric_can_be_queried()
    {
        await Write(new ItriPublishJob(_id, Guid.Empty, "CNC-01", "p", new ItriCnc
        {
            IsConnected = true,
            Controller = new Controller
            {
                OperatingMode = 2, OperatingStatus = 1, AlarmStatus = true, PartCount = 7, Program = "O1",
                Runtime = TimeSpan.FromHours(30), OperationTime = TimeSpan.FromSeconds(12.5), CycleTime = TimeSpan.FromSeconds(3)
            }
        }));
        await Write(Meter(4500));

        var metrics = await _store.ListMetricsAsync(_id, _now.AddMinutes(-1), _now.AddMinutes(1), default);
        var values = new Dictionary<string, double>();
        foreach (var m in metrics) values[m.Key] = Assert.Single((await Series(m.Key)).Points).Average;

        Assert.Equal(new Dictionary<string, double>
        {
            ["part_count"] = 7, ["operation_seconds"] = 12.5, ["runtime_seconds"] = 108000, ["cycle_seconds"] = 3,
            ["operating_status"] = 1, ["operating_mode"] = 2, ["alarm_status"] = 1,
            ["current_ma"] = 4500, ["power_w"] = 1500, ["voltage"] = 220, ["power_factor"] = 0.9, ["total_energy_kwh"] = 12.5, ["frequency"] = 60
        }, values);
    }

    [Fact]
    public async Task Plc_tags_with_any_name_and_type_are_kept_apart()
    {
        await Write(Plc(new("主軸 A,=1", null, 12.5f), new("Count", "D1", 3), new("On", null, true), new("Lot", null, "A-01"), new("voltage", null, 9)));

        var metrics = await _store.ListMetricsAsync(_id, _now.AddMinutes(-1), _now.AddMinutes(1), default);

        Assert.Equal(["Count", "On", "voltage", "主軸 A,=1"], metrics.Select(m => m.Label)); // 文字不能畫成趨勢圖
        Assert.Equal(12.5, Assert.Single((await Series("tag:主軸 A,=1")).Points).Average);
        Assert.Equal(1, Assert.Single((await Series("tag:On")).Points).Average);
        Assert.Equal(9, Assert.Single((await Series("tag:voltage")).Points).Average);
        Assert.Empty((await Series("voltage")).Points); // 與電流環的欄位同名也不會混在一起
        Assert.Empty((await Series("tag:' OR 1=1 --")).Points);
    }

    [Fact]
    public async Task Long_ranges_are_merged_and_keep_the_extremes()
    {
        foreach (var (seconds, value) in new[] { (0, 100.0), (2, 900.0), (4, 200.0) }) await Write(Meter(value), seconds);

        var raw = await Series("current_ma");
        var merged = await Series("current_ma", -3600 * 71, 3600);

        Assert.Equal([100, 900, 200], raw.Points.Select(p => p.Average));
        Assert.Equal(1, raw.BucketSeconds);
        Assert.Equal(519, merged.BucketSeconds);
        Assert.Equal((100, 900), (merged.Points.Min(p => p.Min), merged.Points.Max(p => p.Max)));
        Assert.InRange(merged.Points.Count, 1, 2);
    }

    [Fact]
    public async Task Summary_uses_every_reading_in_the_range()
    {
        foreach (var (seconds, value) in new[] { (0, 100.0), (1, 100.0), (2, 100.0), (600, 900.0), (900, 5.0) }) await Write(Meter(value), seconds);
        await Write(Plc(new PlcTagValue("On", null, true)));
        Task<TelemetrySummary?> Summary(string key) => _store.SummarizeAsync(_id, TelemetryMetric.Find(key)!, _now, _now.AddSeconds(900), default);

        Assert.Equal(new(4, 300, 100, 900, _now, _now.AddSeconds(600)), await Summary("current_ma")); // 依筆數平均，不是依時段平均
        Assert.Equal((1, 1), ((await Summary("tag:On"))!.Count, (await Summary("tag:On"))!.Average));
        Assert.Null(await Summary("part_count"));
        Assert.Null(await Summary("tag:' OR 1=1 --"));
    }

    [Fact]
    public async Task Range_includes_the_start_and_excludes_the_end()
    {
        await Write(Meter(1), 0);
        await Write(Meter(2), 10);

        Assert.Equal([1], (await Series("current_ma", 0, 10)).Points.Select(p => p.Average));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Series("current_ma", 0, 3600 * 73));
    }

    [Fact]
    public async Task Unknown_devices_have_no_data()
    {
        Assert.Empty(await _store.ListMetricsAsync(_id, _now, _now.AddMinutes(1), default));
        Assert.Empty((await Series("part_count")).Points);
    }

    [Fact]
    public async Task Conflicting_types_are_rejected_instead_of_retried()
    {
        TelemetryEntry Entry(object value) => new(_now, _id, true, new("conflict", "x", new Dictionary<string, object> { ["v"] = value }));
        await _store.WriteAsync([Entry(1.5)], default);

        await Assert.ThrowsAsync<TelemetryRejectedException>(() => _store.WriteAsync([Entry("text")], default));
    }

    [Fact]
    public async Task Connection_errors_are_reported_as_unavailable()
    {
        using var down = NewStore("http://127.0.0.1:1");

        await Assert.ThrowsAsync<TelemetryUnavailableException>(() => down.ListMetricsAsync(_id, _now, _now.AddMinutes(1), default));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => down.WriteAsync([.. Meter(1).GetTelemetry().Select(r => new TelemetryEntry(_now, _id, true, r))], default));
    }
}
