using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Persistence;
using EnergyMeterSimulator.Simulation;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;

namespace EnergyMeterSimulator.Tests;

public class EnergyMeterManagerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTime _time = new(T0);
    private readonly MemoryStore _store = new();
    private readonly MqttBrokerManager _brokers = TestBrokers.Create();
    private readonly TopicRegistry _topics = new();
    private readonly EnergyMeterManager _meters;

    public EnergyMeterManagerTests() => _meters = NewManager();

    private EnergyMeterManager NewManager() =>
        new(_store, _brokers, _topics, _time, NullLogger<EnergyMeterManager>.Instance);

    private static EnergyMeterSettings Settings(string name = "meter-01", Guid brokerId = default) =>
        new(name, "factory/finder", brokerId, 3000, 220, 10, 1.5, false);

    private Guid AddMeter(string name = "meter-01", Guid brokerId = default) =>
        _meters.Add(Settings(name, brokerId), 100).Meter!.Id;

    // ---------- 新增 / 編輯 / 刪除 ----------

    [Fact]
    public void Add_saves_the_meter_with_its_initial_energy()
    {
        var id = AddMeter();

        var saved = Assert.Single(_store.Saved);
        Assert.Equal((id, "meter-01", 100), (saved.Id, saved.Name, saved.TotalEnergy));
    }

    [Fact]
    public void Topics_used_by_another_module_are_rejected()
    {
        _topics.TryClaim(Guid.NewGuid(), " PLC ", Guid.Empty, ["factory/finder/meter-01"]);

        Assert.Contains("已被其他 PLC 使用", _meters.Add(Settings()).Error);
        Assert.Equal("meter-02", _meters.Add(Settings("")).Meter!.Settings.Name); // 自動命名會跳過
        Assert.Null(_meters.Add(Settings(brokerId: _brokers.AddBroker("B2"))).Error);
    }

    [Fact]
    public void Blank_names_are_numbered_and_reuse_free_numbers()
    {
        var first = AddMeter("");
        AddMeter("");
        Assert.Equal(["meter-01", "meter-02"], _meters.GetAll().Select(m => m.Settings.Name));

        _meters.Remove(first);

        Assert.Equal("meter-01", _meters.Add(Settings("")).Meter!.Settings.Name);
    }

    [Fact]
    public void Invalid_settings_are_rejected_and_not_saved()
    {
        Assert.NotNull(_meters.Add(Settings("a/b")).Error);
        Assert.NotNull(_meters.Add(Settings(), double.NaN).Error);
        Assert.Equal("找不到指定的 MQTT 連線", _meters.Add(Settings(brokerId: Guid.NewGuid())).Error);

        Assert.Empty(_meters.GetAll());
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public void Same_topic_is_rejected_on_one_broker_but_allowed_on_another()
    {
        AddMeter();

        var duplicate = _meters.Add(Settings(" meter-01 ") with { TopicPrefix = "/factory/finder/" });
        Assert.Contains("已被其他電流環使用", duplicate.Error);

        Assert.Null(_meters.Add(Settings(brokerId: _brokers.AddBroker("B2"))).Error);
    }

    [Fact]
    public void Update_keeps_state_and_accumulated_energy()
    {
        var id = AddMeter();
        _meters.SwitchTo(id, LoadState.Running);
        _time.Advance(600);
        var before = _meters.Get(id)!.TotalEnergy;

        var result = _meters.Update(id, Settings("meter-09") with { RunningCurrent = 50 });

        Assert.Null(result.Error);
        Assert.Equal(LoadState.Running, result.Meter!.State);
        Assert.Equal(before, result.Meter.TotalEnergy, 6);
        Assert.True(before > 100);
    }

    [Fact]
    public void Update_may_keep_its_own_topic_but_not_take_another()
    {
        AddMeter();
        var second = AddMeter("meter-02");

        Assert.Null(_meters.Update(second, Settings("meter-02") with { IntervalMs = 4000 }).Error);
        Assert.Contains("已被其他電流環使用", _meters.Update(second, Settings("meter-01")).Error);
        Assert.Equal("meter-02", _meters.Get(second)!.Settings.Name);
    }

    [Fact]
    public void Removing_the_last_meter_also_clears_the_file()
    {
        var id = AddMeter();

        Assert.True(_meters.Remove(id));

        Assert.Null(_meters.Get(id));
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public void Unknown_meters_are_reported_as_missing()
    {
        var id = Guid.NewGuid();

        Assert.True(_meters.Update(id, Settings()).NotFound);
        Assert.False(_meters.Remove(id));
        Assert.Null(_meters.SwitchTo(id, LoadState.Off));
        Assert.Null(_meters.Disconnect(id));
        Assert.Null(_meters.Reconnect(id));
    }

    // ---------- 控制與發送 ----------

    [Fact]
    public void State_changes_are_saved_immediately()
    {
        var id = AddMeter();

        _meters.SwitchTo(id, LoadState.Running);
        Assert.Equal(LoadState.Running, _store.Saved.Single().State);

        _meters.Disconnect(id);
        Assert.False(_store.Saved.Single().PublishEnabled);
        _meters.Reconnect(id);
        Assert.True(_store.Saved.Single().PublishEnabled);

        var saves = _store.SaveCount;
        _meters.SwitchTo(id, LoadState.Running); // 已經是運轉，不需再存檔
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public void Only_due_meters_are_taken_for_publishing()
    {
        var id = AddMeter();
        _meters.Disconnect(AddMeter("meter-02"));
        _meters.TakeDueMessages(T0);

        Assert.Empty(_meters.TakeDueMessages(_time.Advance(2)));

        var job = Assert.Single(_meters.TakeDueMessages(_time.Advance(1)));
        Assert.Equal((id, "factory/finder/meter-01"), (job.SourceId, job.Topic));
        Assert.Equal("factory/finder/meter-01", Assert.Single(job.GetMessages()).Topic);
    }

    [Fact]
    public void Publish_results_are_shown_and_cleared_by_the_next_success()
    {
        var id = AddMeter();
        var job = _meters.TakeDueMessages(T0).Single();

        _meters.ReportPublished(id, job.Data, T0, "尚未連線");
        Assert.Equal("尚未連線", _meters.Get(id)!.LastError);

        _meters.ReportPublished(id, job.Data, T0, null);
        Assert.Null(_meters.Get(id)!.LastError);

        _meters.ReportPublished(Guid.NewGuid(), job.Data, T0, null); // 發送途中被刪除的電流環，不應出錯
    }

    // ---------- 存檔與重啟 ----------

    [Fact]
    public void Checkpoint_saves_every_30_seconds_including_disconnected_meters()
    {
        var id = AddMeter();
        _meters.SwitchTo(id, LoadState.Running);
        _meters.Disconnect(id); // 電表斷線，但機台仍在用電
        var saves = _store.SaveCount;

        _meters.CheckpointIfDue(_time.Advance(29));
        Assert.Equal(saves, _store.SaveCount);

        _meters.CheckpointIfDue(_time.Advance(1));
        Assert.Equal(saves + 1, _store.SaveCount);
        Assert.True(_store.Saved.Single().TotalEnergy > 100);
    }

    [Fact]
    public void Restart_continues_from_the_saved_energy_without_counting_downtime()
    {
        var id = AddMeter();
        _meters.SwitchTo(id, LoadState.Running);
        _time.Advance(600);
        _meters.SaveAll();
        var energy = _meters.Get(id)!.TotalEnergy;
        _time.Advance(3600);

        var restarted = NewManager();

        Assert.Equal(LoadState.Running, restarted.Get(id)!.State);
        Assert.Equal(energy, restarted.Get(id)!.TotalEnergy, 6);
        _time.Advance(600);
        Assert.True(restarted.Get(id)!.TotalEnergy > energy);
    }

    [Fact]
    public void Storage_failures_do_not_stop_the_simulation()
    {
        _store.Fail = true;

        var id = AddMeter();
        Assert.Equal(LoadState.Running, _meters.SwitchTo(id, LoadState.Running)!.State);
        Assert.Single(_meters.TakeDueMessages(T0));
        _meters.SaveAll();

        Assert.True(_meters.Remove(id));
    }

    // ---------- 與 MQTT 連線的關係 ----------

    [Fact]
    public void Broker_in_use_cannot_be_removed()
    {
        var broker = _brokers.AddBroker("B2");
        var id = AddMeter(brokerId: broker);

        Assert.NotNull(_brokers.Remove(broker, _meters.CountByBroker).Error);

        _meters.Remove(id);
        Assert.Null(_brokers.Remove(broker, _meters.CountByBroker).Error);
    }

    [Fact]
    public void Concurrent_adds_never_produce_duplicate_topics()
    {
        Parallel.For(0, 50, _ => _meters.Add(Settings("")));

        Assert.Equal(50, _meters.GetAll().Select(m => m.Settings.Topic).Distinct().Count());
        Assert.Equal(50, _store.Saved.Count);
    }

    private sealed class MemoryStore : IEnergyMeterStore
    {
        public List<EnergyMeterDefinition> Saved { get; private set; } = [];
        public int SaveCount { get; private set; }
        public bool Fail { get; set; }

        public IReadOnlyList<EnergyMeterDefinition> Load() => Saved;

        public void Save(IEnumerable<EnergyMeterDefinition> meters)
        {
            if (Fail) throw new IOException("磁碟已滿");
            SaveCount++;
            Saved = [.. meters];
        }
    }
}
