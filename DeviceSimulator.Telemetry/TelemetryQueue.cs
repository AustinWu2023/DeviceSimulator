using System.Diagnostics.Metrics;
using System.Threading.Channels;
using MqttBrokerManagement;

namespace DeviceSimulator.Telemetry;

/// <summary>等待寫入的數據。滿了會丟棄最舊的，不會讓發送等待。佇列長度與丟棄筆數會列入指標</summary>
internal sealed class TelemetryQueue : ITelemetrySink, IDisposable
{
    public const int DefaultCapacity = 50_000;

    private readonly Meter _meter = new("DeviceSimulator.Telemetry");
    private readonly Channel<TelemetryEntry> _channel;
    private long _dropped;

    public TelemetryQueue() : this(DefaultCapacity) { }

    internal TelemetryQueue(int capacity)
    {
        var dropped = _meter.CreateCounter<long>("device_simulator.telemetry.dropped", "{entry}", "佇列已滿而丟棄的數據筆數");
        _channel = Channel.CreateBounded<TelemetryEntry>(
            new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ =>
            {
                Interlocked.Increment(ref _dropped);
                dropped.Add(1);
            });
        _meter.CreateObservableGauge("device_simulator.telemetry.queue.length", () => Count, "{entry}", "等待寫入 InfluxDB 的數據筆數");
    }

    public int Count => _channel.Reader.Count;

    public void Record(TelemetryEntry entry) => _channel.Writer.TryWrite(entry);

    public ValueTask<bool> WaitAsync(CancellationToken ct) => _channel.Reader.WaitToReadAsync(ct);

    public List<TelemetryEntry> Take(int max)
    {
        var items = new List<TelemetryEntry>();
        while (items.Count < max && _channel.Reader.TryRead(out var item)) items.Add(item);
        return items;
    }

    /// <summary>上次呼叫後丟棄的筆數</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    public void Dispose() => _meter.Dispose();
}
