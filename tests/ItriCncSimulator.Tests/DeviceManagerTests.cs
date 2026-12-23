using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;

namespace ItriCncSimulator.Tests;

public class DeviceManagerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTime _time = new(T0);
    private readonly MemoryStore<DeviceDefinition> _store = new(d => d.Id);
    private readonly MemoryRunStore _runs = new();
    private readonly MqttBrokerManager _brokers = TestBrokers.Create();
    private readonly TopicRegistry _topics = new();
    private readonly DeviceManager _devices;

    public DeviceManagerTests() => _devices = NewManager();

    private DeviceManager NewManager() =>
        new(_store, _runs, _brokers, _topics, new RandomMachineSignals(), _time, NullLogger<DeviceManager>.Instance);

    private static DeviceSettings Settings(string name = "CNC-01", Guid brokerId = default) =>
        new(name, "factory/line1", brokerId, 1000);

    private Guid AddDevice(string name = "CNC-01", Guid brokerId = default) =>
        _devices.Add(Settings(name, brokerId)).Device!.Id;

    // ---------- 新增 / 編輯 / 刪除 ----------

    [Fact]
    public void Add_saves_the_device_immediately()
    {
        var id = AddDevice();

        Assert.Equal("CNC-01", _store.Saved[id].Name);
        Assert.Equal("factory/line1/CNC-01", _devices.Get(id)!.BaseTopic);
    }

    [Fact]
    public void Any_published_topic_used_by_another_module_is_rejected()
    {
        _topics.TryClaim(Guid.NewGuid(), " PLC ", Guid.Empty, ["factory/line1/CNC-01/controller/partcount"]);
        _topics.TryClaim(Guid.NewGuid(), " PLC ", Guid.Empty, ["factory/line1/CNC-02"]); // 只是上層路徑，不會收到相同訊息

        Assert.Contains("已被其他 PLC 使用", _devices.Add(Settings()).Error);
        Assert.Null(_devices.Add(Settings("CNC-02")).Error);
    }

    [Fact]
    public void Blank_names_are_numbered_and_reuse_free_numbers()
    {
        var first = AddDevice("");
        AddDevice("");
        Assert.Equal(["Mock-CNC-01", "Mock-CNC-02"], _devices.GetAll().Select(d => d.Name));

        _devices.Remove(first);

        Assert.Equal("Mock-CNC-01", _devices.Add(Settings("")).Device!.Name);
    }

    [Fact]
    public void Invalid_settings_are_rejected_and_not_saved()
    {
        Assert.NotNull(_devices.Add(Settings("a/b")).Error);
        Assert.Equal("找不到指定的 MQTT 連線", _devices.Add(Settings(brokerId: Guid.NewGuid())).Error);

        Assert.Empty(_devices.GetAll());
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public void Same_topic_is_rejected_on_one_broker_but_allowed_on_another()
    {
        AddDevice();

        // 前後空白與斜線不同，正規化後仍是同一個 Topic
        var duplicate = _devices.Add(new DeviceSettings(" CNC-01 ", "/factory/line1/", Guid.Empty, 1000));
        Assert.Contains("已被其他設備使用", duplicate.Error);

        Assert.Null(_devices.Add(Settings(brokerId: _brokers.AddBroker("B2"))).Error);
        Assert.Equal(2, _devices.GetAll().Count);
    }

    [Fact]
    public void Update_keeps_production_state_and_part_count()
    {
        var id = AddDevice();
        _devices.StartProduction(id);
        _time.Advance(5);

        var result = _devices.Update(id, Settings("CNC-09"));

        Assert.Null(result.Error);
        Assert.Equal(("CNC-09", ProductionState.Running, 5),
            (result.Device!.Name, result.Device.State, result.Device.PartCount));
        Assert.Equal("CNC-09", _store.Saved[id].Name);
    }

    [Fact]
    public void Update_may_keep_its_own_topic_but_not_take_another()
    {
        AddDevice();
        var second = AddDevice("CNC-02");

        Assert.Null(_devices.Update(second, Settings("CNC-02") with { IntervalMs = 2000 }).Error);
        Assert.Contains("已被其他設備使用", _devices.Update(second, Settings("CNC-01")).Error);
        Assert.Equal("CNC-02", _devices.Get(second)!.Name);
    }

    [Fact]
    public void Remove_deletes_the_saved_device()
    {
        var id = AddDevice();

        Assert.True(_devices.Remove(id));

        Assert.Null(_devices.Get(id));
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public void Unknown_devices_are_reported_as_missing()
    {
        var id = Guid.NewGuid();

        Assert.True(_devices.Update(id, Settings()).NotFound);
        Assert.False(_devices.Remove(id));
        Assert.Null(_devices.StartProduction(id));
        Assert.Null(_devices.RaiseAlarm(id, AlarmType.All[0]));
        Assert.Null(_devices.PowerOff(id));
    }

    // ---------- 控制 ----------

    [Fact]
    public void State_changes_are_saved_immediately()
    {
        var id = AddDevice();

        _devices.StartProduction(id);
        Assert.Equal(ProductionState.Running, _store.Saved[id].State);

        _time.Advance(3);
        _devices.PauseProduction(id);
        Assert.Equal((ProductionState.Paused, 3), (_store.Saved[id].State, _store.Saved[id].PartCount));

        _devices.RaiseAlarm(id, AlarmType.All[0]);
        Assert.Equal(AlarmType.All[0].Code, _store.Saved[id].ActiveAlarmCode);
        _devices.ClearAlarm(id);
        Assert.Null(_store.Saved[id].ActiveAlarmCode);

        _devices.FinishProduction(id);
        Assert.Equal((ProductionState.Idle, 0), (_store.Saved[id].State, _store.Saved[id].PartCount));

        _devices.PowerOff(id);
        Assert.False(_store.Saved[id].PublishEnabled);
        _devices.PowerOn(id);
        Assert.True(_store.Saved[id].PublishEnabled);
    }

    [Fact]
    public void Operations_not_allowed_in_the_current_state_do_not_save()
    {
        var id = AddDevice();
        var saves = _store.SaveCount;

        Assert.Equal(ProductionState.Idle, _devices.PauseProduction(id)!.State);

        Assert.Equal(saves, _store.SaveCount);
    }

    // ---------- 發送 ----------

    [Fact]
    public void Only_due_devices_are_taken_for_publishing()
    {
        var id = AddDevice();
        var off = AddDevice("CNC-02");
        _devices.PowerOff(off);
        _devices.TakeDueMessages(_time.GetUtcNow()); // 新增後的第一筆與離線訊息

        Assert.Empty(_devices.TakeDueMessages(_time.Advance(0.5)));

        var job = Assert.Single(_devices.TakeDueMessages(_time.Advance(0.5)));
        Assert.Equal((id, "factory/line1/CNC-01"), (job.SourceId, job.Topic));
        Assert.Equal(11, job.GetMessages().Count());
    }

    [Fact]
    public void Publish_results_are_shown_and_cleared_by_the_next_success()
    {
        var id = AddDevice();
        var job = _devices.TakeDueMessages(T0).Single();

        _devices.ReportPublished(id, job.Data, T0, "尚未連線");
        Assert.Equal("尚未連線", _devices.Get(id)!.LastError);

        _devices.ReportPublished(id, job.Data, T0, null);
        Assert.Null(_devices.Get(id)!.LastError);
        Assert.Equal(T0, _devices.Get(id)!.LastPublishedAt);

        _devices.ReportPublished(Guid.NewGuid(), job.Data, T0, null); // 發送途中被刪除的設備，不應出錯
    }

    // ---------- 存檔與重啟 ----------

    [Fact]
    public void Checkpoint_saves_powered_on_devices_every_30_seconds()
    {
        var id = AddDevice();
        _devices.PowerOff(AddDevice("CNC-02"));
        _devices.StartProduction(id);
        var saves = _store.SaveCount;

        _devices.CheckpointIfDue(_time.Advance(29));
        Assert.Equal(saves, _store.SaveCount);

        _devices.CheckpointIfDue(_time.Advance(1));
        Assert.Equal(saves + 1, _store.SaveCount);
        Assert.Equal(30, _store.Saved[id].PartCount);
    }

    [Fact]
    public void Restart_restores_devices_and_continues_from_the_saved_count()
    {
        var id = AddDevice();
        _devices.StartProduction(id);
        _devices.RaiseAlarm(id, AlarmType.All[1]);
        _time.Advance(10);
        _devices.SaveAll();
        _time.Advance(3600); // 停機一小時，不應計入

        var restarted = NewManager();

        var d = restarted.Get(id)!;
        Assert.Equal(("CNC-01", ProductionState.Running, 10, AlarmType.All[1].Code),
            (d.Name, d.State, d.PartCount, d.ActiveAlarm!.Code));
        _time.Advance(5);
        Assert.Equal(15, restarted.Get(id)!.PartCount);
    }

    [Fact]
    public void Storage_failures_do_not_stop_the_simulation()
    {
        _store.Fail = true;

        var id = AddDevice();
        Assert.Equal(ProductionState.Running, _devices.StartProduction(id)!.State);
        Assert.Single(_devices.TakeDueMessages(_time.Advance(1)));
        _devices.SaveAll();

        Assert.True(_devices.Remove(id));
        Assert.Empty(_devices.GetAll());
    }

    [Fact]
    public void Failed_writes_are_retried_at_the_next_checkpoint()
    {
        var removed = AddDevice("CNC-01");
        var kept = AddDevice("CNC-02");

        _store.Fail = true;
        _devices.PowerOff(kept); // 停止發送的設備不在定期存檔的範圍，也要補上
        _devices.Remove(removed);
        Assert.True(_store.Saved[kept].PublishEnabled);

        _store.Fail = false;
        _devices.CheckpointIfDue(_time.Advance(30));
        Assert.False(_store.Saved[kept].PublishEnabled);
        Assert.Equal([kept], _store.Saved.Keys);

        var saves = _store.SaveCount;
        _devices.CheckpointIfDue(_time.Advance(30)); // 補上後就不再重複
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public void Unsaved_brokers_are_retried_before_the_devices_that_use_them()
    {
        var store = new MemoryStore<BrokerDefinition>(b => b.Id) { Fail = true };
        var brokers = TestBrokers.Create(store);
        var devices = new DeviceManager(_store, _runs, brokers, new TopicRegistry(), new RandomMachineSignals(), _time, NullLogger<DeviceManager>.Instance);
        var broker = brokers.AddBroker("B2");
        Assert.Empty(store.Saved);

        store.Fail = false;
        Assert.Null(devices.Add(new DeviceSettings("CNC-01", "p", broker, 1000)).Error);
        Assert.Equal([broker], store.Saved.Keys);
    }

    // ---------- 與 MQTT 連線的關係 ----------

    [Fact]
    public void Broker_in_use_cannot_be_removed()
    {
        var broker = _brokers.AddBroker("B2");
        var id = AddDevice(brokerId: broker);

        Assert.NotNull(_brokers.Remove(broker, _devices.CountByBroker).Error);

        _devices.Remove(id);
        Assert.Null(_brokers.Remove(broker, _devices.CountByBroker).Error);
    }

    [Fact]
    public void Devices_cannot_be_added_to_a_broker_while_it_is_being_removed()
    {
        var broker = _brokers.AddBroker("B2");
        DeviceResult? added = null;

        var removed = _brokers.Remove(broker, id =>
        {
            added = _devices.Add(Settings(brokerId: id)); // 在確認使用數的同時有人新增設備
            return _devices.CountByBroker(id);
        });

        Assert.Null(removed.Error);
        Assert.Equal("找不到指定的 MQTT 連線", added!.Error);
    }

    [Fact]
    public void Concurrent_adds_never_produce_duplicate_topics()
    {
        Parallel.For(0, 50, _ => _devices.Add(Settings("")));

        Assert.Equal(50, _devices.GetAll().Select(d => d.BaseTopic).Distinct().Count());
        Assert.Equal(50, _store.Saved.Count);
    }

    // ---------- 生產紀錄 ----------

    [Fact]
    public void Each_production_is_recorded_from_start_to_finish()
    {
        var id = AddDevice();
        Assert.Empty(_runs.Runs); // 待機不記錄

        _devices.StartProduction(id);
        _time.Advance(10);
        _devices.RaiseAlarm(id, AlarmType.All[0]);
        _devices.PauseProduction(id);
        _time.Advance(5);
        _devices.StartProduction(id);
        _time.Advance(20);
        _devices.FinishProduction(id);
        _devices.FinishProduction(id); // 待機時再按一次不會多一筆

        var run = Assert.Single(_runs.Runs);
        Assert.Equal((ProductionSourceType.Itri, id, "CNC-01", ProductionEndReason.Completed), (run.SourceType, run.SourceId, run.SourceName, run.EndReason));
        Assert.Equal((30, 30.0, 5.0, 1), (run.PartCount, run.ActiveSeconds, run.PausedSeconds, run.AlarmCount));
        Assert.Equal(ProductionPauseReason.Manual, run.Events.Single(e => e.Type == ProductionEventType.Paused).Reason);

        _devices.StartProduction(id);
        Assert.Equal(2, _runs.Runs.Count);
    }

    [Fact]
    public void Turning_off_the_device_pauses_the_run_as_power_off()
    {
        var id = AddDevice();
        _devices.StartProduction(id);
        _devices.PowerOff(id);

        var run = Assert.Single(_runs.Runs);
        Assert.Equal(ProductionRunStatus.Paused, run.Status);
        Assert.Equal(ProductionPauseReason.PowerOff, run.Events[^1].Reason);
    }

    [Fact]
    public void Deleting_a_device_ends_its_run_and_keeps_the_record()
    {
        var id = AddDevice();
        _devices.StartProduction(id);
        _time.Advance(8);
        _devices.Remove(id);

        var run = Assert.Single(_runs.Runs);
        Assert.Equal((ProductionEndReason.DeviceDeleted, 8), (run.EndReason, run.PartCount));
    }

    [Fact]
    public void A_run_continues_after_a_restart_without_counting_the_downtime()
    {
        var id = AddDevice();
        _devices.StartProduction(id);
        _time.Advance(10);
        _devices.SaveAll();

        _time.Advance(3600);
        var restarted = NewManager();
        _time.Advance(30);
        restarted.CheckpointIfDue(_time.GetUtcNow());

        var run = Assert.Single(_runs.Runs);
        Assert.Equal((ProductionRunStatus.Running, 40, 40.0), (run.Status, run.PartCount, run.ActiveSeconds));
        Assert.Single(run.Events);
    }
}
