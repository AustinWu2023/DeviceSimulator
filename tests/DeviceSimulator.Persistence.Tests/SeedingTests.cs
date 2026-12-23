using System.Diagnostics;
using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using MqttBrokerManagement;
using Npgsql;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Persistence.Tests;

public sealed class SeedingTests : DatabaseTest
{
    private void WriteJson(string file, string json)
    {
        var path = Path.Combine(Root, "data", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    private string[] Keys()
    {
        using var db = NewContext(NewServices());
        return [.. db.SeedHistories.Select(h => h.Key).OrderBy(k => k)];
    }

    // ---------- 範例設備 ----------

    [Fact]
    public async Task First_start_creates_demo_devices_that_do_not_publish()
    {
        await NewServices().InitializeDatabaseAsync();

        var itri = NewStore<DeviceDefinition>().Load();
        var meters = NewStore<EnergyMeterDefinition>().Load();
        var plcs = NewStore<PlcDefinition>().Load();
        Assert.Equal(["Demo-CNC-01", "Demo-CNC-02"], itri.Select(d => d.Name));
        Assert.Equal((ProductionState.Paused, 120, 2), (itri[1].State, itri[1].PartCount, itri[1].Alarms.Count));
        Assert.Equal([LoadState.Running, LoadState.Standby], meters.Select(m => m.State));
        Assert.Equal([PlcCategory.Fanuc, PlcCategory.S7], plcs.Select(p => p.Category));
        Assert.Equal(CncState.Machining, plcs[0].Cnc!.State);
        Assert.Null(plcs[1].Cnc);

        Assert.All(itri, d => Assert.False(d.PublishEnabled));
        Assert.All(meters, m => Assert.False(m.PublishEnabled));
        Assert.All(plcs, p => Assert.False(p.PublishEnabled));
        Assert.All(itri.Select(d => d.TopicPrefix).Concat(meters.Select(m => m.TopicPrefix)).Concat(plcs.Select(p => p.TopicPrefix)),
            prefix => Assert.StartsWith("demo/", prefix));
        foreach (var plc in plcs) Plc.Restore(plc, T0); // 內容符合規則，載入時不會被略過
    }

    [Fact]
    public async Task Deleted_demo_devices_do_not_come_back()
    {
        await NewServices().InitializeDatabaseAsync();
        foreach (var d in NewStore<DeviceDefinition>().Load()) NewStore<DeviceDefinition>().Delete(d.Id);

        await NewServices().InitializeDatabaseAsync();
        Assert.Empty(NewStore<DeviceDefinition>().Load());
        Assert.Equal(["accounts-v1", "demo-v1"], Keys());
    }

    [Fact]
    public async Task Demo_devices_can_be_turned_off()
    {
        await NewServices(("Database:SeedDemoData", "false")).InitializeDatabaseAsync();
        Assert.Empty(NewStore<DeviceDefinition>().Load());
        Assert.Equal(["accounts-v1"], Keys()); // 帳號仍要建立，否則沒有人能登入
    }

    // ---------- 匯入 JSON ----------

    private const string Brokers = """
        [{"id":"bbbbbbbb-0000-0000-0000-000000000000","name":"Line 2","host":"h","port":1883,"username":"u","password":"secret","useTls":false,"defaultTopicPrefix":"p","createdAt":"2026-01-01T08:00:00+08:00"}]
        """;

    [Fact]
    public async Task Existing_json_files_are_imported_once_and_kept()
    {
        WriteJson("brokers.json", Brokers);
        WriteJson("devices/default/CNC-01_11111111.json", """
            {"id":"11111111-0000-0000-0000-000000000000","name":"CNC-01","topicPrefix":"t","intervalMs":1000,"state":"Paused","partCount":7,
             "runtime":"1.02:03:04.5000000","program":"O1234","activeAlarmCode":"2001","createdAt":"2026-01-01T09:00:00+08:00",
             "alarmHistory":"1001 主軸過載;2026-01-01 16:00:00.000| 2001| EX |  DOOR OPEN;2026-01-01 16:00:01.000| 3001| PS | 找不到加工程式"}
            """);
        WriteJson("devices.json", """
            [{"id":"22222222-0000-0000-0000-000000000000","name":"CNC-02","brokerId":"bbbbbbbb-0000-0000-0000-000000000000"},
             {"id":"11111111-0000-0000-0000-000000000000","name":"OLD"}]
            """);
        WriteJson("current-loops.json", """[{"id":"33333333-0000-0000-0000-000000000000","name":"meter-01","totalEnergy":12.5,"state":"Running"}]""");
        WriteJson("plcs.json", """
            [{"id":"44444444-0000-0000-0000-000000000000","name":"plc-01","tags":[{"name":"Count","address":"D1","dataType":"Int32","mode":"Increment"}],"values":{"Count":"42"}}]
            """);

        await NewServices().InitializeDatabaseAsync();

        Assert.Equal("secret", NewStore<BrokerDefinition>().Load().Single().Password);
        var devices = NewStore<DeviceDefinition>().Load().ToDictionary(d => d.Name);
        Assert.Equal(2, devices.Count);
        var cnc = devices["CNC-01"];
        Assert.Equal((ProductionState.Paused, 7, "O1234", "2001"), (cnc.State, cnc.PartCount, cnc.Program, cnc.ActiveAlarmCode));
        Assert.Equal(new TimeSpan(1, 2, 3, 4, 500), cnc.Runtime);
        Assert.Equal("2026-01-01 16:00:00.000| 2001| EX |  DOOR OPEN;2026-01-01 16:00:01.000| 3001| PS | 找不到加工程式",
            AlarmRecord.ToHistory(cnc.Alarms));
        Assert.NotNull(devices["CNC-02"].BrokerId);
        Assert.Equal(12.5, NewStore<EnergyMeterDefinition>().Load().Single().TotalEnergy);
        Assert.Equal("42", NewStore<PlcDefinition>().Load().Single().Values["Count"]);

        var data = Path.Combine(Root, "data");
        Assert.False(File.Exists(Path.Combine(data, "brokers.json")));
        Assert.Equal(4, Directory.GetFiles(data, "*.json.migrated-*").Length);
        Assert.Single(Directory.GetDirectories(data, "devices.migrated-*"));
        Assert.Equal(["accounts-v1", "json-import"], Keys()); // 不會再加入範例設備

        WriteJson("brokers.json", "[]");
        await NewServices().InitializeDatabaseAsync();
        Assert.Single(NewStore<BrokerDefinition>().Load());
    }

    [Fact]
    public async Task Invalid_json_items_are_skipped_without_losing_the_files()
    {
        WriteJson("brokers.json", "{ broken");
        WriteJson("devices/default/bad.json", "{ broken");
        WriteJson("devices/default/good.json", """{"id":"11111111-0000-0000-0000-000000000000","name":"CNC-01"}""");
        WriteJson("devices/x/orphan.json", """{"id":"22222222-0000-0000-0000-000000000000","name":"CNC-02","brokerId":"bbbbbbbb-0000-0000-0000-000000000000"}""");
        WriteJson("devices/default/same-topic.json", """{"id":"55555555-0000-0000-0000-000000000000","name":"CNC-01","createdAt":"2026-01-01T09:00:00Z"}""");
        WriteJson("current-loops.json", $$"""
            [{"id":"33333333-0000-0000-0000-000000000000","name":"meter-01","state":"Unknown"},
             {"id":"66666666-0000-0000-0000-000000000000","name":"meter-02","topicPrefix":"{{new string('a', 501)}}"},
             {"id":"77777777-0000-0000-0000-000000000000","name":"meter-03"}]
            """);
        WriteJson("plcs.json", """[{"id":"44444444-0000-0000-0000-000000000000","name":"no-tags"}]""");

        await NewServices().InitializeDatabaseAsync();

        Assert.Equal("CNC-01", Assert.Single(NewStore<DeviceDefinition>().Load()).Name);
        Assert.Equal("meter-03", Assert.Single(NewStore<EnergyMeterDefinition>().Load()).Name);
        Assert.Empty(NewStore<PlcDefinition>().Load());
        Assert.Single(Directory.GetFiles(Path.Combine(Root, "data"), "bad.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_database_with_devices_is_left_alone()
    {
        NewStore<BrokerDefinition>().Save([new BrokerDefinition { Id = Guid.NewGuid(), Name = "B", Host = "h", CreatedAt = T0 }]);
        WriteJson("brokers.json", Brokers);

        await NewServices().InitializeDatabaseAsync();
        Assert.Equal("B", Assert.Single(NewStore<BrokerDefinition>().Load()).Name);
        Assert.True(File.Exists(Path.Combine(Root, "data/brokers.json")));
    }

    // ---------- 連線 ----------

    [Fact]
    public async Task Startup_stops_when_the_database_stays_unreachable()
    {
        var services = NewServices(("ConnectionStrings:DeviceSimulator", "Host=127.0.0.1;Port=1;Database=x;Username=x"),
            ("Database:StartupTimeoutSeconds", "1"));
        var elapsed = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => services.InitializeDatabaseAsync());
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 1, 15);
    }

    [Fact]
    public async Task Missing_connection_string_is_explained()
    {
        var services = NewServices(("ConnectionStrings:DeviceSimulator", ""));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => services.InitializeDatabaseAsync());
        Assert.Contains("ConnectionStrings__DeviceSimulator", error.Message);
    }
}
