using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Tests;

/// <summary>ServiceDefaults 用名稱「Npgsql」收集資料庫的追蹤與計量，套件改名時儀表板會看不到資料但不會出錯</summary>
public class TelemetryTests : DatabaseTest
{
    [Fact]
    public void Queries_are_reported_as_traces_and_metrics_named_Npgsql()
    {
        var queries = new ConcurrentBag<string?>();
        var instruments = new ConcurrentBag<string>();
        using var traces = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => queries.Add(activity.GetTagItem("db.query.text") as string),
        };
        ActivitySource.AddActivityListener(traces);
        using var metrics = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name == "Npgsql") instruments.Add(instrument.Name);
            },
        };
        metrics.Start();

        NewStore<BrokerDefinition>().Load();

        Assert.Contains(queries, q => q?.Contains("mqtt_brokers") == true);
        Assert.NotEmpty(instruments);
    }
}
