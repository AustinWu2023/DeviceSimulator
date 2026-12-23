using Microsoft.Extensions.Logging.Abstractions;

namespace MqttBrokerManagement.Tests;

public class ProductionRunTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Source = Guid.NewGuid();
    private static readonly ProductionAlarm Alarm = new("2003", "SPINDLE OVERHEAT");

    private static ProductionStatus Machining(int parts, ProductionAlarm? alarm = null) => new(true, null, parts, "O1", alarm);
    private static ProductionStatus Paused(int parts, ProductionPauseReason reason = ProductionPauseReason.Manual) => new(true, reason, parts, "O1", null);
    private static readonly ProductionStatus Idle = new(false, null, 0, "O1", null);

    private static ProductionRun Start(int parts = 0) =>
        ProductionRun.Start(ProductionSourceType.Itri, Source, "CNC-01", Machining(parts), T0);

    [Fact]
    public void Time_and_parts_are_split_between_machining_and_pause()
    {
        var run = Start(parts: 100);
        run.Observe(Machining(110), T0.AddSeconds(10));
        run.Observe(Paused(110), T0.AddSeconds(10));
        run.Observe(Machining(110), T0.AddSeconds(15));
        run.Observe(Machining(130), T0.AddSeconds(35));
        run.Observe(Idle, T0.AddSeconds(35)); // 件數已歸零，產量保留

        var saved = run.ToDefinition();
        Assert.Equal((ProductionRunStatus.Finished, 100, 30, 30.0, 5.0),
            (saved.Status, saved.PartCountAtStart, saved.PartCount, saved.ActiveSeconds, saved.PausedSeconds));
        Assert.Equal((T0.AddSeconds(35), ProductionEndReason.Completed), (saved.EndedAt, saved.EndReason));
        Assert.Equal([ProductionEventType.Started, ProductionEventType.Paused, ProductionEventType.Resumed, ProductionEventType.Finished],
            saved.Events.Select(e => e.Type));
        Assert.Equal([1, 2, 3, 4], saved.Events.Select(e => e.Sequence));
    }

    [Fact]
    public void Alarms_are_counted_and_replaced_alarms_are_cleared_first()
    {
        var run = Start();
        run.Observe(Machining(1, Alarm), T0.AddSeconds(1));
        run.Observe(Machining(1, Alarm), T0.AddSeconds(2)); // 同一個警報不重複記錄
        run.Observe(Machining(1, new("3001", "x")), T0.AddSeconds(3));

        var saved = run.ToDefinition();
        Assert.Equal(2, saved.AlarmCount);
        Assert.Equal([(ProductionEventType.AlarmRaised, "2003"), (ProductionEventType.AlarmCleared, "2003"), (ProductionEventType.AlarmRaised, "3001")],
            saved.Events.Skip(1).Select(e => (e.Type, e.AlarmCode!)));
    }

    [Fact]
    public void Downtime_and_existing_alarms_are_ignored_after_a_restart()
    {
        var run = Start();
        run.Observe(Machining(10, Alarm), T0.AddSeconds(10));

        var restored = ProductionRun.Restore(run.ToDefinition() with { Events = [] }, T0.AddHours(1));
        restored.Observe(Machining(10, Alarm), T0.AddHours(1));
        restored.Observe(Machining(15, Alarm), T0.AddHours(1).AddSeconds(5));

        var saved = restored.ToDefinition();
        Assert.Equal((15.0, 0.0, 15, 1), (saved.ActiveSeconds, saved.PausedSeconds, saved.PartCount, saved.AlarmCount));
        Assert.Empty(saved.Events);
    }

    [Fact]
    public void A_clock_moved_backwards_does_not_reduce_the_time()
    {
        var run = Start();
        run.Observe(Machining(10), T0.AddSeconds(10));
        run.Observe(Machining(10), T0.AddSeconds(5));

        Assert.Equal(10, run.ToDefinition().ActiveSeconds);
    }

    [Fact]
    public void Finished_runs_and_paused_starts_are_rejected()
    {
        var run = Start();
        run.EndByDeletion(T0.AddSeconds(1));

        Assert.Throws<InvalidOperationException>(() => run.Observe(Machining(1), T0.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => run.EndByDeletion(T0.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => ProductionRun.Start(ProductionSourceType.Itri, Source, "x", Paused(0), T0));
    }

    [Fact]
    public void Runs_finished_during_an_outage_are_saved_once_when_the_database_returns()
    {
        var store = new MemoryRunStore { Fail = true };
        var recorder = new ProductionRecorder(store, ProductionSourceType.Itri, [Source], T0, NullLogger.Instance);
        void Report(ProductionStatus status, double seconds)
        {
            recorder.Observe(Source, "CNC-01", status, T0.AddSeconds(seconds));
            recorder.Save();
        }

        Report(Machining(0), 0);
        Report(Machining(10), 10);
        Report(Idle, 10);
        Report(Machining(0), 20);
        Assert.Empty(store.Runs);

        store.Fail = false;
        Report(Machining(5), 25);
        Report(Machining(6), 26);

        Assert.Equal([10, 6], store.Runs.Select(r => r.PartCount));
        Assert.Equal([1, 2], store.Runs[0].Events.Select(e => e.Sequence));
        Assert.Equal([1], store.Runs[1].Events.Select(e => e.Sequence));
    }

    [Fact]
    public void An_open_run_of_a_missing_device_is_closed_at_startup()
    {
        var store = new MemoryRunStore();
        store.Save([Start().ToDefinition()]);

        var recorder = new ProductionRecorder(store, ProductionSourceType.Itri, [], T0.AddHours(1), NullLogger.Instance);
        recorder.Save();

        Assert.Equal(ProductionEndReason.DeviceDeleted, Assert.Single(store.Runs).EndReason);
        Assert.Equal(0, store.Runs[0].ActiveSeconds);
    }
}
