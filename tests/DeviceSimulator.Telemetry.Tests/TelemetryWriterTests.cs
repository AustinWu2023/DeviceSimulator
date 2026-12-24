using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;

namespace DeviceSimulator.Telemetry.Tests;

public class TelemetryWriterTests
{
    private readonly FakeStore _store = new();

    private static TelemetryEntry Entry(int i) => new(DateTimeOffset.UnixEpoch.AddSeconds(i), Guid.Empty, true,
        new TelemetryRow(TelemetryTables.Itri, "x", new Dictionary<string, object> { ["part_count"] = (long)i }));

    private TelemetryWriter NewWriter(TelemetryQueue queue) => new(queue, _store, TimeProvider.System, NullLogger<TelemetryWriter>.Instance);

    private static int[] Values(IEnumerable<TelemetryEntry> entries) => [.. entries.Select(e => (int)(long)e.Row.Fields["part_count"])];

    [Fact]
    public void A_full_queue_drops_the_oldest_and_counts_them()
    {
        var queue = new TelemetryQueue(3);
        for (var i = 0; i < 5; i++) queue.Record(Entry(i));

        Assert.Equal(2, queue.TakeDropped());
        Assert.Equal(0, queue.TakeDropped());
        Assert.Equal([2, 3, 4], Values(queue.Take(10)));
    }

    [Fact]
    public void Queue_length_and_dropped_entries_are_reported_as_metrics()
    {
        using var metrics = new MetricRecorder("DeviceSimulator.Telemetry");
        using var queue = new TelemetryQueue(3);
        for (var i = 0; i < 5; i++) queue.Record(Entry(i));
        metrics.Observe();

        // 其他測試的佇列也會列入，只確認有這個佇列的數值
        Assert.Contains(3, metrics.Find("device_simulator.telemetry.queue.length"));
        Assert.True(metrics.Find("device_simulator.telemetry.dropped").Sum() >= 2);
    }

    [Fact]
    public async Task Failed_data_is_kept_and_written_after_recovery()
    {
        var queue = new TelemetryQueue();
        _store.Failures = 1;
        using var writer = NewWriter(queue);
        for (var i = 0; i < 3; i++) queue.Record(Entry(i));

        await writer.StartAsync(default);
        await WaitUntil(() => _store.Prepared); // 第一次建立資料庫失敗後會重試
        _store.Failures = 1;                    // 接著寫入也失敗一次
        await WaitUntil(() => _store.Written.Count == 3);
        await writer.StopAsync(default);

        Assert.Equal([0, 1, 2], Values(_store.Written));
    }

    [Fact]
    public async Task Rejected_data_does_not_block_later_data()
    {
        var queue = new TelemetryQueue();
        _store.Reject = true;
        using var writer = NewWriter(queue);
        queue.Record(Entry(1));

        await writer.StartAsync(default);
        await WaitUntil(() => _store.Rejected > 0);
        _store.Reject = false;
        queue.Record(Entry(2));
        await WaitUntil(() => !_store.Written.IsEmpty);
        await writer.StopAsync(default);

        Assert.Equal([2], Values(_store.Written));
    }

    [Fact]
    public async Task Remaining_data_is_written_on_shutdown()
    {
        var queue = new TelemetryQueue();
        using var writer = NewWriter(queue);
        await writer.StartAsync(default);
        await WaitUntil(() => _store.Prepared);
        for (var i = 0; i < TelemetryWriter.BatchSize + 10; i++) queue.Record(Entry(i));

        await writer.StopAsync(default);

        Assert.Equal(TelemetryWriter.BatchSize + 10, _store.Written.Count);
    }

    [Fact]
    public async Task Shutdown_is_quick_when_the_database_is_down()
    {
        var queue = new TelemetryQueue();
        _store.Failures = int.MaxValue;
        using var writer = NewWriter(queue);
        queue.Record(Entry(1));
        await writer.StartAsync(default);

        await writer.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(6));

        Assert.Empty(_store.Written);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition(), "等待逾時");
    }

    private sealed class FakeStore : ITelemetryStore
    {
        public ConcurrentQueue<TelemetryEntry> Written { get; } = [];
        public int Failures { get; set; }
        public volatile bool Reject;
        public int Rejected { get; private set; }
        public bool Prepared { get; private set; }
        public string Target => "fake";

        public Task PrepareAsync(CancellationToken ct)
        {
            ThrowIfFailing();
            Prepared = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(IReadOnlyCollection<TelemetryEntry> entries, CancellationToken ct)
        {
            ThrowIfFailing();
            if (Reject)
            {
                Rejected++;
                throw new TelemetryRejectedException("型別不符", new Exception());
            }
            foreach (var e in entries) Written.Enqueue(e);
            return Task.CompletedTask;
        }

        private void ThrowIfFailing()
        {
            if (Failures > 0)
            {
                Failures--;
                throw new HttpRequestException("連不上");
            }
        }
    }
}
