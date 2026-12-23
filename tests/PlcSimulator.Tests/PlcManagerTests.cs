using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace PlcSimulator.Tests;

public class PlcManagerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTime _time = new(T0);
    private readonly MemoryStore<PlcDefinition> _store = new(d => d.Id);
    private readonly MemoryRunStore _runs = new();
    private readonly MqttBrokerManager _brokers = TestBrokers.Create();
    private readonly TopicRegistry _topics = new();
    private readonly PlcManager _plcs;

    public PlcManagerTests() => _plcs = NewManager();

    private PlcManager NewManager() => new(_store, _runs, _brokers, _topics, _time, NullLogger<PlcManager>.Instance);

    private static PlcSettings Settings(string name = "plc-01", Guid brokerId = default) =>
        new(name, "factory/plc", brokerId, 1000, [new("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 1000)]);

    private Guid AddPlc(string name = "plc-01", Guid brokerId = default) => _plcs.Add(Settings(name, brokerId)).Plc!.Id;

    [Theory]
    [InlineData("factory/line1", "factory/line1/plc")]
    [InlineData(null, "plc")]
    public void Default_prefix_is_derived_from_the_broker(string? broker, string expected) =>
        Assert.Equal(expected, PlcManager.DefaultPrefix(broker));

    [Fact]
    public void Blank_names_are_numbered_and_reuse_free_numbers()
    {
        var first = AddPlc("");
        AddPlc("");
        Assert.Equal(["plc-01", "plc-02"], _plcs.GetAll().Select(p => p.Settings.Name));

        _plcs.Remove(first);

        Assert.Equal("plc-01", _plcs.Add(Settings("")).Plc!.Settings.Name);
    }

    [Fact]
    public void Invalid_settings_are_rejected_and_not_saved()
    {
        Assert.NotNull(_plcs.Add(Settings("a/b")).Error);
        Assert.Equal("找不到指定的 MQTT 連線", _plcs.Add(Settings(brokerId: Guid.NewGuid())).Error);
        Assert.Empty(_plcs.GetAll());
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public void Same_topic_is_rejected_on_one_broker_but_allowed_on_another()
    {
        var id = AddPlc();

        Assert.Contains("已被其他 PLC 使用", _plcs.Add(Settings(" plc-01 ") with { TopicPrefix = "/factory/plc/" }).Error);
        Assert.Null(_plcs.Update(id, Settings() with { IntervalMs = 2000 }).Error); // 自己的 Topic 不算重複
        Assert.Null(_plcs.Add(Settings(brokerId: _brokers.AddBroker("B2"))).Error);
    }

    [Fact]
    public void Unknown_plcs_are_reported_as_missing()
    {
        var id = Guid.NewGuid();
        Assert.True(_plcs.Update(id, Settings()).NotFound);
        Assert.False(_plcs.Remove(id));
        Assert.Null(_plcs.SetRunning(id, true));
        Assert.Null(_plcs.SetPublishing(id, true));
    }

    [Fact]
    public void State_changes_are_saved_only_when_something_changed()
    {
        var id = AddPlc();
        _plcs.SetRunning(id, false);
        _plcs.SetPublishing(id, false);
        Assert.False(_store.Saved.Values.Single().Running);
        Assert.False(_store.Saved.Values.Single().PublishEnabled);

        var saves = _store.SaveCount;
        _plcs.SetRunning(id, false);
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public void Due_plcs_publish_one_message_and_results_are_recorded()
    {
        var id = AddPlc();

        var job = Assert.Single(_plcs.TakeDueMessages(T0));
        Assert.Equal("factory/plc/plc-01", Assert.Single(job.GetMessages()).Topic);
        Assert.Empty(_plcs.TakeDueMessages(T0.AddSeconds(0.5)));

        _plcs.ReportPublished(id, job.Data, T0, "尚未連線");
        Assert.Equal("尚未連線", _plcs.Get(id)!.LastError);
        _plcs.ReportPublished(id, job.Data, T0, null);
        Assert.Equal((null, T0), (_plcs.Get(id)!.LastError, _plcs.Get(id)!.LastPublishedAt));
        _plcs.ReportPublished(Guid.NewGuid(), job.Data, T0, null); // 發送途中被刪除，不應出錯
    }

    [Fact]
    public void Checkpoint_saves_values_every_30_seconds_and_restart_continues()
    {
        var id = AddPlc();
        var saves = _store.SaveCount;
        for (var i = 0; i < 29; i++) _plcs.TakeDueMessages(_time.Advance(1));

        _plcs.CheckpointIfDue(_time.GetUtcNow());
        Assert.Equal(saves, _store.SaveCount);
        _plcs.CheckpointIfDue(_time.Advance(1));
        Assert.Equal(saves + 1, _store.SaveCount);

        _time.Advance(3600);
        Assert.Equal(29m, NewManager().Get(id)!.Values.Single().Value); // 停機期間不計
    }

    [Fact]
    public void A_broken_entry_does_not_stop_the_others_from_loading()
    {
        AddPlc();
        var broken = new PlcDefinition { Id = Guid.NewGuid(), Name = "broken" }; // 沒有點位
        _store.Save([broken]);

        var restarted = NewManager();
        Assert.Equal("plc-01", Assert.Single(restarted.GetAll()).Settings.Name);
        restarted.SaveAll();
        Assert.Contains(broken.Id, _store.Saved.Keys); // 略過的資料仍保留在存檔中
    }

    [Fact]
    public void Topics_used_by_another_module_are_rejected_until_released()
    {
        var other = Guid.NewGuid();
        _topics.TryClaim(other, "電流環", Guid.Empty, ["factory/plc/plc-01"]);

        Assert.Contains("已被其他電流環使用", _plcs.Add(Settings()).Error);
        Assert.Equal("plc-02", _plcs.Add(Settings("")).Plc!.Settings.Name); // 自動命名會跳過
        var id = AddPlc("plc-03");
        Assert.Contains("已被其他電流環使用", _plcs.Update(id, Settings()).Error);
        Assert.Equal("plc-03", _plcs.Get(id)!.Settings.Name);

        _topics.Release(other);
        Assert.Null(_plcs.Update(id, Settings()).Error);
        Assert.False(_topics.IsTaken(Guid.Empty, ["factory/plc/plc-03"])); // 改名後釋放舊的 Topic
        _plcs.Remove(id);
        Assert.False(_topics.IsTaken(Guid.Empty, ["factory/plc/plc-01"]));
    }

    [Fact]
    public void Storage_failures_do_not_stop_the_simulation()
    {
        _store.Fail = true;
        var id = AddPlc();
        Assert.Single(_plcs.TakeDueMessages(T0));
        _plcs.SaveAll();
        Assert.True(_plcs.Remove(id));
    }

    [Fact]
    public void Broker_in_use_cannot_be_removed()
    {
        var broker = _brokers.AddBroker("B2");
        var id = AddPlc(brokerId: broker);
        Assert.NotNull(_brokers.Remove(broker, _plcs.CountByBroker).Error);

        _plcs.Remove(id);
        Assert.Null(_brokers.Remove(broker, _plcs.CountByBroker).Error);
    }

    [Fact]
    public void Concurrent_adds_never_produce_duplicate_topics()
    {
        Parallel.For(0, 50, _ => _plcs.Add(Settings("")));
        Assert.Equal(50, _plcs.GetAll().Select(p => p.Settings.Topic).Distinct().Count());
    }

    // ---------- 生產紀錄 ----------

    private Guid AddCnc() => _plcs.Add(Settings("cnc-01") with
    {
        Category = PlcCategory.Fanuc, Tags = PlcManager.DefaultTagsOf(PlcCategory.Fanuc)
    }).Plc!.Id;

    [Fact]
    public void Cnc_production_is_recorded_until_it_returns_to_idle()
    {
        var id = AddCnc(); // 新增後就是加工中
        _plcs.SetCncState(id, CncState.FeedHold);
        _plcs.SetCncState(id, CncState.Machining);
        _plcs.SetRunning(id, false);
        _plcs.SetRunning(id, true);
        _plcs.SetCncState(id, CncState.Alarm);
        _plcs.SetCncState(id, CncState.EmergencyStop);
        _plcs.SetCncState(id, CncState.Idle);

        var run = Assert.Single(_runs.Runs);
        Assert.Equal((ProductionSourceType.Cnc, ProductionEndReason.Completed, 1), (run.SourceType, run.EndReason, run.AlarmCount));
        Assert.Equal([ProductionPauseReason.FeedHold, ProductionPauseReason.PlcStop, ProductionPauseReason.Alarm],
            run.Events.Where(e => e.Type == ProductionEventType.Paused).Select(e => e.Reason!.Value));

        _plcs.SetCncState(id, CncState.Machining);
        Assert.Equal(2, _runs.Runs.Count);
    }

    [Fact]
    public void Cnc_parts_are_counted_from_the_start_of_the_run()
    {
        var id = AddCnc();
        RunFor(200);
        _plcs.SetCncState(id, CncState.Idle);
        _plcs.SetCncState(id, CncState.Machining);
        RunFor(100);
        _plcs.SaveAll();

        Assert.Equal((0, 2), (_runs.Runs[0].PartCountAtStart, _runs.Runs[0].PartCount));
        Assert.Equal((2, 1), (_runs.Runs[1].PartCountAtStart, _runs.Runs[1].PartCount));

        void RunFor(int seconds)
        {
            for (var i = 0; i < seconds; i++) _plcs.TakeDueMessages(_time.Advance(1));
        }
    }

    [Fact]
    public void Generic_plcs_have_no_production_records()
    {
        var id = AddPlc();
        _plcs.SetRunning(id, false);
        _plcs.Remove(id);

        Assert.Empty(_runs.Runs);
    }
}
