using System.Diagnostics.Metrics;

namespace MqttBrokerManagement;

/// <summary>
/// MQTT 發送與連線的指標，由 ServiceDefaults 依名稱「DeviceSimulator.*」收集，沒有啟用 OpenTelemetry 時幾乎沒有負擔。
/// 標籤只用模組、連線與結果：設備 Id 或 Topic 會隨設備數量增加，讓資料量暴增。
/// </summary>
internal sealed class MqttMetrics : IDisposable
{
    public const string Success = "success";
    public const string Failed = "failed";
    /// <summary>尚未連線，沒有嘗試發送</summary>
    public const string Skipped = "skipped";

    // 預設的區間是以毫秒設計，用秒記錄時會全部落在同一格。發送逾時是 5 秒
    private static readonly InstrumentAdvice<double> Seconds = new()
    {
        HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.2, 0.5, 1, 2.5, 5, 10]
    };

    private readonly Meter _meter = new("DeviceSimulator.Mqtt");
    private readonly Counter<long> _publishes;
    private readonly Histogram<double> _publishDuration;
    private readonly Histogram<double> _cycleDuration;
    private readonly Counter<long> _connectionsLost;

    /// <param name="connections">目前所有連線的名稱與狀態，收集指標時才呼叫</param>
    public MqttMetrics(Func<IEnumerable<(string Broker, bool IsConnected)>> connections)
    {
        _publishes = _meter.CreateCounter<long>("device_simulator.publish.count", "{publish}",
            "設備發送的次數，一次可能包含多則訊息");
        _publishDuration = _meter.CreateHistogram("device_simulator.publish.duration", "s",
            "一台設備發送一次的耗時，不含略過的", tags: null, advice: Seconds);
        _cycleDuration = _meter.CreateHistogram("device_simulator.publish.cycle.duration", "s",
            "一輪發送的耗時，包含等待所有設備送完與存檔，不含沒有設備到期的", tags: null, advice: Seconds);
        _connectionsLost = _meter.CreateCounter<long>("device_simulator.mqtt.connection.lost", "{connection}",
            "已連線後中斷並重新連線的次數");
        _meter.CreateObservableGauge("device_simulator.mqtt.connection.up",
            () => connections().Select(c => new Measurement<int>(c.IsConnected ? 1 : 0, Broker(c.Broker))),
            unit: null, "MQTT 是否已連線：1 已連線，0 未連線");
    }

    /// <param name="duration">略過時為 null</param>
    public void Published(string module, string broker, string result, TimeSpan? duration)
    {
        KeyValuePair<string, object?> moduleTag = new("module", module), resultTag = new("result", result);
        _publishes.Add(1, moduleTag, Broker(broker), resultTag);
        if (duration is { } d) _publishDuration.Record(d.TotalSeconds, moduleTag, Broker(broker), resultTag);
    }

    public void CycleCompleted(string module, TimeSpan duration) =>
        _cycleDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("module", module));

    public void ConnectionLost(string broker) => _connectionsLost.Add(1, Broker(broker));

    public void Dispose() => _meter.Dispose();

    private static KeyValuePair<string, object?> Broker(string name) => new("broker", name);
}
