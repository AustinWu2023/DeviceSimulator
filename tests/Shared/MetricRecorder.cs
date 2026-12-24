using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Tests.Shared;

/// <summary>記錄指定 Meter 的所有數值。同名的 Meter 都會收到，平行執行的測試請用標籤區分</summary>
internal sealed class MetricRecorder : IDisposable
{
    private readonly ConcurrentQueue<(string Name, double Value, KeyValuePair<string, object?>[] Tags)> _values = [];
    private readonly MeterListener _listener = new();

    public MetricRecorder(string meterName)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == meterName) listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<int>((i, value, tags, _) => _values.Enqueue((i.Name, value, tags.ToArray())));
        _listener.SetMeasurementEventCallback<long>((i, value, tags, _) => _values.Enqueue((i.Name, value, tags.ToArray())));
        _listener.SetMeasurementEventCallback<double>((i, value, tags, _) => _values.Enqueue((i.Name, value, tags.ToArray())));
        _listener.Start();
    }

    /// <summary>讀取一次目前的狀態（ObservableGauge）</summary>
    public void Observe() => _listener.RecordObservableInstruments();

    public IReadOnlyList<double> Find(string name, params (string Key, object Value)[] tags) =>
        [.. _values.Where(v => v.Name == name && tags.All(t => v.Tags.Any(x => x.Key == t.Key && Equals(x.Value, t.Value))))
            .Select(v => v.Value)];

    public void Dispose() => _listener.Dispose();
}
