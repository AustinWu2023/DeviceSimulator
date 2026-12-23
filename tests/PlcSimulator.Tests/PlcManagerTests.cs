using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Options;
using PlcSimulator.Persistence;
using PlcSimulator.Simulation;

namespace PlcSimulator.Tests;

public class PlcManagerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTime _time = new(T0);
    private readonly MemoryStore _store = new();
    private readonly MqttBrokerManager _brokers = TestBrokers.Create();
    private readonly TopicRegistry _topics = new();
    private readonly PlcManager _plcs;

    public PlcManagerTests() => _plcs = NewManager();

    private PlcManager NewManager() => new(_store, _brokers, _topics, _time, NullLogger<PlcManager>.Instance);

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
        Assert.False(_store.Saved.Single().Running);
        Assert.False(_store.Saved.Single().PublishEnabled);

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
        _store.Saved.Insert(0, new PlcDefinition { Id = Guid.NewGuid(), Name = "broken" }); // 沒有點位

        Assert.Equal("plc-01", Assert.Single(NewManager().GetAll()).Settings.Name);
        Assert.Equal(1, _store.BackupCount);
    }

    [Fact]
    public void Valid_files_are_not_backed_up()
    {
        AddPlc();
        NewManager();
        Assert.Equal(0, _store.BackupCount);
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
    public void Skipped_plcs_stay_in_the_backup_after_the_next_save()
    {
        var directory = Directory.CreateTempSubdirectory("plc-store-tests-").FullName;
        try
        {
            var store = new JsonFilePlcStore(
                Microsoft.Extensions.Options.Options.Create(new PlcStorageOptions { PlcsFile = "plcs.json" }),
                new FakeEnvironment(directory), NullLogger<JsonFilePlcStore>.Instance);
            AddPlc();
            store.Save([.. _store.Saved, new PlcDefinition { Id = Guid.NewGuid(), Name = "broken" }]);

            new PlcManager(store, _brokers, new TopicRegistry(), _time, NullLogger<PlcManager>.Instance).SaveAll();

            Assert.DoesNotContain("broken", File.ReadAllText(Path.Combine(directory, "plcs.json")));
            var backup = Assert.Single(Directory.GetFiles(directory, "plcs.json.invalid-*"));
            Assert.Contains("broken", File.ReadAllText(backup));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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

    [Fact]
    public void Json_file_keeps_tags_and_values()
    {
        var directory = Directory.CreateTempSubdirectory("plc-store-tests-").FullName;
        try
        {
            JsonFilePlcStore NewStore() => new(
                Microsoft.Extensions.Options.Options.Create(new PlcStorageOptions { PlcsFile = "data/plcs.json" }),
                new FakeEnvironment(directory), NullLogger<JsonFilePlcStore>.Instance);
            AddPlc();
            NewStore().Save(_store.Saved);

            var loaded = Assert.Single(NewStore().Load());

            Assert.Equal(_store.Saved.Single().Tags, loaded.Tags);
            Assert.Equal("0", loaded.Values["Count"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FakeEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class MemoryStore : IPlcStore
    {
        public List<PlcDefinition> Saved { get; private set; } = [];
        public int SaveCount { get; private set; }
        public int BackupCount { get; private set; }
        public bool Fail { get; set; }

        public IReadOnlyList<PlcDefinition> Load() => Saved;

        public string Backup()
        {
            BackupCount++;
            return "backup";
        }

        public void Save(IEnumerable<PlcDefinition> plcs)
        {
            if (Fail) throw new IOException("磁碟已滿");
            SaveCount++;
            Saved = [.. plcs];
        }
    }
}
