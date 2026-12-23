using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using Microsoft.EntityFrameworkCore;
using MqttBrokerManagement;
using Npgsql;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Persistence.Tests;

public sealed class StoreTests : DatabaseTest
{
    private static readonly Guid Id1 = Guid.Parse("11111111-0000-0000-0000-000000000000");
    private static readonly Guid Id2 = Guid.Parse("22222222-0000-0000-0000-000000000000");
    private static readonly Guid BrokerId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000000");

    // 每個欄位都給非預設值，漏掉任何一個都會被發現

    private static BrokerDefinition Broker(string name = "Line 2") => new()
    {
        Id = BrokerId, Name = name, Host = "mqtt.example.com", Port = 8883, Username = "user", Password = "secret",
        UseTls = true, AllowUntrustedCertificate = true, DefaultTopicPrefix = "factory/line2", CreatedAt = T0
    };

    private static DeviceDefinition Itri(Guid id, string name = "CNC-01") => new()
    {
        Id = id, Name = name, TopicPrefix = "factory/line1", BrokerId = null, IntervalMs = 2000, State = ProductionState.Paused,
        PublishEnabled = false, PartCount = 7, Runtime = new TimeSpan(30, 1, 2, 3, 456), OperationTime = TimeSpan.FromSeconds(12.5),
        Program = "O1234", ActiveAlarmCode = "2003", CreatedAt = T0,
        Alarms = [Alarm(1), Alarm(2, "3001")]
    };

    private static AlarmRecord Alarm(int second, string code = "2003") =>
        new(T0.AddSeconds(second), code, AlarmType.Find(code)!.Level, AlarmType.Find(code)!.Message);

    private static PlcDefinition Fanuc() => new()
    {
        Id = Id1, Name = "cnc-01", Category = PlcCategory.Fanuc, TopicPrefix = "p", BrokerId = Guid.Empty, IntervalMs = 3000,
        Running = false, PublishEnabled = false, CreatedAt = T0,
        Tags =
        [
            new PlcTag("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "5", -1.5m, 99999.25m, 0.001m),
            new PlcTag("count", "", PlcDataType.String, PlcTagMode.Fixed, "文字"), // 名稱區分大小寫
            new PlcTag("Speed", "R0", PlcDataType.Real, PlcTagMode.Linked, "", Signal: CncSignal.SpindleSpeed)
        ],
        Values = new() { ["Count"] = "42", ["count"] = "文字", ["Speed"] = "3000" },
        Cnc = new CncDefinition { State = CncState.Alarm, CycleSeconds = 12.5, OperationSeconds = 345.75, PartCount = 9, AlarmCode = "SP9001" }
    };

    [Fact]
    public void Migrations_match_the_current_model()
    {
        using var db = NewContext(NewServices());
        Assert.False(db.Database.HasPendingModelChanges(), "修改資料表後請執行 dotnet ef migrations add");
    }

    [Fact]
    public void Every_field_survives_a_restart()
    {
        var itri = Itri(Id1);
        itri.BrokerId = BrokerId;
        var meter = new EnergyMeterDefinition
        {
            Id = Id1, Name = "meter-01", TopicPrefix = "p", BrokerId = BrokerId, IntervalMs = 4000, Voltage = 380.5, RunningCurrent = 20.25,
            StandbyCurrent = 2.125, Reversed = true, State = LoadState.Running, PublishEnabled = false, TotalEnergy = 1234.56789, CreatedAt = T0
        };
        NewStore<BrokerDefinition>().Save([Broker()]);
        NewStore<DeviceDefinition>().Save([itri]);
        NewStore<EnergyMeterDefinition>().Save([meter]);
        NewStore<PlcDefinition>().Save([Fanuc()]);

        AssertSame(Broker(), Assert.Single(NewStore<BrokerDefinition>().Load()));
        AssertSame(itri, Assert.Single(NewStore<DeviceDefinition>().Load()));
        AssertSame(meter, Assert.Single(NewStore<EnergyMeterDefinition>().Load()));
        AssertSame(Fanuc(), Assert.Single(NewStore<PlcDefinition>().Load()));
    }

    [Fact]
    public void Items_are_loaded_in_creation_order_and_converted_to_utc()
    {
        var first = Itri(Id2, "CNC-02");
        var second = Itri(Id1);
        first.CreatedAt = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(8)); // UTC 01:00
        NewStore<DeviceDefinition>().Save([second, first]);

        var loaded = NewStore<DeviceDefinition>().Load();
        Assert.Equal(["CNC-02", "CNC-01"], loaded.Select(d => d.Name));
        Assert.Equal(first.CreatedAt, loaded[0].CreatedAt);
        Assert.Equal(TimeSpan.Zero, loaded[0].CreatedAt.Offset);
    }

    [Fact]
    public void Saving_a_plc_changes_only_the_tags_that_differ()
    {
        var store = NewStore<PlcDefinition>();
        store.Save([Fanuc()]);
        var countId = TagId("Count");
        var speedId = TagId("Speed");
        var updatedAt = Scalar<DateTime>("SELECT updated_at FROM plcs");

        var changed = Fanuc();
        changed.Tags = [changed.Tags[2], changed.Tags[0], new PlcTag("New", "R9")]; // 換順序、刪除 count、新增 New
        changed.Values = new() { ["Speed"] = "10", ["Count"] = "43", ["New"] = "0" };
        store.Save([changed]);

        AssertSame(changed, Assert.Single(store.Load()));
        Assert.Equal((countId, speedId), (TagId("Count"), TagId("Speed")));
        Assert.True(Scalar<DateTime>("SELECT updated_at FROM plcs") > updatedAt); // 只有點位改變，PLC 也算更新

        updatedAt = Scalar<DateTime>("SELECT updated_at FROM plcs");
        store.Save([changed]);
        Assert.Equal(updatedAt, Scalar<DateTime>("SELECT updated_at FROM plcs")); // 沒有改變就不寫入

        long TagId(string name) => Scalar<long>($"SELECT id FROM plc_tags WHERE name = '{name}'");
    }

    [Fact]
    public void All_alarms_are_kept_but_only_the_latest_are_loaded()
    {
        var store = NewStore<DeviceDefinition>();
        var device = Device.Create(new DeviceSettings("CNC-01", "p", Guid.Empty, 1000), new RandomMachineSignals(), T0);
        for (var i = 1; i <= 15; i++)
        {
            // 100ns 的時間精度比資料庫高，不可因此重複寫入
            device.RaiseAlarm(AlarmType.All[i % 2], T0.AddSeconds(i).AddTicks(i));
            store.Save([device.ToDefinition(T0.AddSeconds(i))]);
        }

        Assert.Equal(15, Count("itri_alarm_logs"));
        var loaded = Assert.Single(NewStore<DeviceDefinition>().Load());
        Assert.Equal(Device.MaxAlarmHistory, loaded.Alarms.Count);
        Assert.Equal(AlarmRecord.ToHistory(device.ToDefinition(T0).Alarms), AlarmRecord.ToHistory(loaded.Alarms));

        var restored = Device.Restore(loaded, new RandomMachineSignals(), T0.AddSeconds(20));
        restored.ClearAlarm(T0.AddSeconds(20));
        restored.RaiseAlarm(AlarmType.All[0], T0.AddSeconds(21));
        store.Save([restored.ToDefinition(T0.AddSeconds(21))]);
        Assert.Equal(16, Count("itri_alarm_logs"));
    }

    [Fact]
    public void Broker_password_is_encrypted_and_not_rewritten_when_unchanged()
    {
        var store = NewStore<BrokerDefinition>();
        store.Save([Broker()]);
        var encrypted = Encrypted();
        Assert.DoesNotContain("secret", encrypted);

        store.Save([Broker("Line 3")]);
        Assert.Equal(encrypted, Encrypted());

        var changed = Broker();
        changed.Password = "new";
        store.Save([changed]);
        Assert.NotEqual(encrypted, Encrypted());
        Assert.Equal("new", NewStore<BrokerDefinition>().Load().Single().Password);

        string Encrypted() => Scalar<string>("SELECT password_encrypted FROM mqtt_brokers");
    }

    [Fact]
    public void Losing_the_keys_only_loses_the_password()
    {
        NewStore<BrokerDefinition>().Save([Broker()]);
        Directory.Delete(Path.Combine(Root, "data/keys"), recursive: true);

        var loaded = Assert.Single(NewStore<BrokerDefinition>().Load());
        Assert.Null(loaded.Password);
        Assert.Equal(("mqtt.example.com", "user"), (loaded.Host, loaded.Username));
    }

    [Fact]
    public void A_rejected_item_does_not_block_the_others()
    {
        var store = NewStore<DeviceDefinition>();
        var bad = Itri(Id2, "CNC-02");
        bad.BrokerId = Guid.NewGuid(); // 不存在的連線

        Assert.Throws<AggregateException>(() => store.Save([bad, Itri(Id1)]));
        Assert.Equal("CNC-01", Assert.Single(store.Load()).Name);
    }

    [Fact]
    public void Database_rejects_duplicates_and_removing_a_broker_in_use()
    {
        var brokers = NewStore<BrokerDefinition>();
        var devices = NewStore<DeviceDefinition>();
        brokers.Save([Broker()]);
        var sameName = Broker("LINE 2");
        sameName.Id = Guid.NewGuid();
        Assert.Throws<DbUpdateException>(() => brokers.Save([sameName]));

        devices.Save([Itri(Id1)]);
        Assert.Throws<DbUpdateException>(() => devices.Save([Itri(Id2)])); // 系統預設連線內的 Topic 也不可重複

        var other = Itri(Id2);
        other.BrokerId = BrokerId;
        devices.Save([other]); // 不同連線可以使用相同 Topic
        Assert.Throws<PostgresException>(() => brokers.Delete(BrokerId));

        devices.Delete(Id2);
        brokers.Delete(BrokerId);
        Assert.Equal(0, Count("mqtt_brokers"));
    }

    [Fact]
    public void Deleting_a_device_removes_its_details()
    {
        NewStore<DeviceDefinition>().Save([Itri(Id1)]);
        NewStore<PlcDefinition>().Save([Fanuc()]);
        Assert.Equal((2, 3, 1), (Count("itri_alarm_logs"), Count("plc_tags"), Count("cnc_states")));

        NewStore<DeviceDefinition>().Delete(Id1);
        NewStore<PlcDefinition>().Delete(Id1);
        NewStore<PlcDefinition>().Delete(Id1); // 已經不存在，不應出錯
        Assert.Equal((0, 0, 0), (Count("itri_alarm_logs"), Count("plc_tags"), Count("cnc_states")));
    }
}
