using ItriCncSimulator.Infrastructure.MqttMessageBuilder;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;

namespace ItriCncSimulator.Tests;

public class DeviceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid OtherBroker = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    private static readonly IMachineSignals Signals = new RandomMachineSignals();

    private static Device NewDevice(int intervalMs = 1000) =>
        Device.Create(new DeviceSettings("CNC-01", "factory/line1", Device.DefaultBrokerId, intervalMs), Signals, T0);

    private sealed class FixedSignals : IMachineSignals
    {
        public bool NextIsConnected() => false;
        public int NextOperatingMode() => 1;
        public TimeSpan NextCycleTime() => TimeSpan.FromSeconds(42);
        public string NextProgramName() => "O7777";
    }

    [Fact]
    public void Machine_signals_can_be_replaced()
    {
        var d = Device.Create(new DeviceSettings("CNC-01", "", Device.DefaultBrokerId, 1000), new FixedSignals(), T0);

        var data = d.TakeDueMessage(T0)!;

        Assert.False(data.IsConnected);
        Assert.Equal(1, data.Controller.OperatingMode);
        Assert.Equal(TimeSpan.FromSeconds(42), data.Controller.CycleTime);
        Assert.Equal("O7777", data.Controller.Program);
    }

    // ---------- 建立與驗證 ----------

    [Fact]
    public void Create_starts_idle_with_zero_count_and_publishing_enabled()
    {
        var d = Device.Create(new DeviceSettings("  CNC-01 ", " /factory/line1/ ", OtherBroker, 1000), Signals, T0);

        Assert.Equal("CNC-01", d.Settings.Name);
        Assert.Equal("factory/line1", d.Settings.TopicPrefix);
        Assert.Equal("factory/line1/CNC-01", d.Settings.BaseTopic);
        Assert.Equal(OtherBroker, d.Settings.BrokerId);
        Assert.Equal(ProductionState.Idle, d.State);
        Assert.True(d.PublishEnabled);
        Assert.Equal(0, d.PartCountAt(At(10)));
        Assert.NotNull(d.TakeDueMessage(T0)); // 新增後立即發送
    }

    [Theory]
    [InlineData("", "p", 1000, "請輸入設備名稱")]
    [InlineData("a/b", "p", 1000, "設備名稱不可包含 / + # 字元")]
    [InlineData("a+b", "p", 1000, "設備名稱不可包含 / + # 字元")]
    [InlineData("ok", "p/#", 1000, "Topic 前綴不可包含 + # 字元")]
    [InlineData("ok", "p", 999, "發送間隔需介於 1 到 3600 秒")]
    [InlineData("ok", "p", 3_600_001, "發送間隔需介於 1 到 3600 秒")]
    public void Create_rejects_invalid_settings(string name, string prefix, int intervalMs, string expected)
    {
        var ex = Assert.Throws<DeviceValidationException>(() =>
            Device.Create(new DeviceSettings(name, prefix, Device.DefaultBrokerId, intervalMs), Signals, T0));
        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public void Create_rejects_name_longer_than_limit()
    {
        Assert.Throws<DeviceValidationException>(() =>
            Device.Create(new DeviceSettings(new string('a', Device.MaxNameLength + 1), "", Device.DefaultBrokerId, 1000), Signals, T0));
    }

    // ---------- 生產狀態機 ----------

    [Fact]
    public void Running_device_adds_one_part_per_whole_second()
    {
        var d = NewDevice();
        Assert.True(d.StartProduction(T0));

        Assert.Equal(0, d.PartCountAt(At(0.9)));
        Assert.Equal(2, d.PartCountAt(At(2.9)));
        Assert.Equal(60, d.PartCountAt(At(60)));
    }

    [Fact]
    public void Start_is_ignored_when_already_running()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        Assert.False(d.StartProduction(At(5)));
        Assert.Equal(10, d.PartCountAt(At(10))); // 計數基準沒有被重設
    }

    [Fact]
    public void Pause_keeps_count_and_resume_continues_from_it()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        Assert.True(d.PauseProduction(At(5.5)));
        Assert.Equal(ProductionState.Paused, d.State);
        Assert.Equal(5, d.PartCountAt(At(100))); // 暫停後不再累加

        Assert.True(d.StartProduction(At(100)));
        Assert.Equal(8, d.PartCountAt(At(103)));
    }

    [Fact]
    public void Pause_is_ignored_when_not_running()
    {
        var d = NewDevice();
        Assert.False(d.PauseProduction(T0));
        Assert.Equal(ProductionState.Idle, d.State);
    }

    [Fact]
    public void Stop_resets_count_and_returns_to_idle()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        Assert.True(d.FinishProduction(At(30)));
        Assert.Equal(ProductionState.Idle, d.State);
        Assert.Equal(0, d.PartCountAt(At(60)));
    }

    [Fact]
    public void Operating_status_follows_production_state()
    {
        var d = NewDevice();
        Assert.Equal(0, d.TakeDueMessage(T0)!.Controller.OperatingStatus);

        d.StartProduction(At(1));
        Assert.Equal(2, d.TakeDueMessage(At(1))!.Controller.OperatingStatus);

        d.PauseProduction(At(2));
        Assert.Equal(1, d.TakeDueMessage(At(2))!.Controller.OperatingStatus);
    }

    [Theory]
    [InlineData(1000, 6)]
    [InlineData(2000, 3)]
    [InlineData(3000, 2)]
    public void Part_count_grows_by_one_per_interval(int intervalMs, int expectedAfterSixSeconds)
    {
        var d = NewDevice(intervalMs);
        d.StartProduction(T0);

        Assert.Equal(0, d.PartCountAt(At(intervalMs / 1000.0 - 0.1)));
        Assert.Equal(1, d.PartCountAt(At(intervalMs / 1000.0)));
        Assert.Equal(expectedAfterSixSeconds, d.PartCountAt(At(6)));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(3000)]
    public void Each_publish_while_running_has_exactly_one_more_part(int intervalMs)
    {
        var d = NewDevice(intervalMs);
        d.StartProduction(At(0.13));

        // 背景排程每 200ms 檢查一次，發送會比預定時間晚一點，但不能累積誤差而漏掉或重複件數
        var counts = new List<int>();
        for (var ms = 200; ms <= 120_000; ms += 200)
            if (d.TakeDueMessage(T0.AddMilliseconds(ms)) is { } data) counts.Add(data.Controller.PartCount);

        Assert.Equal(Enumerable.Range(0, counts.Count), counts);
        Assert.Equal(120_000 / intervalMs, counts.Count);
    }

    [Fact]
    public void Changing_interval_while_running_keeps_count_and_uses_new_speed()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        d.Reconfigure(new DeviceSettings(d.Settings.Name, d.Settings.TopicPrefix, d.Settings.BrokerId, 5000), At(10));
        Assert.Equal(10, d.PartCountAt(At(14.9)));
        Assert.Equal(11, d.PartCountAt(At(15)));
        Assert.Equal(TimeSpan.FromSeconds(15), d.OperationTimeAt(At(15))); // 加工時間不受影響
    }

    // ---------- 發送排程 ----------

    [Fact]
    public void Publishes_once_per_interval()
    {
        var d = NewDevice(intervalMs: 5000);

        Assert.NotNull(d.TakeDueMessage(T0));
        Assert.Null(d.TakeDueMessage(At(4.9)));
        Assert.NotNull(d.TakeDueMessage(At(5)));
    }

    [Fact]
    public void State_change_publishes_immediately()
    {
        var d = NewDevice(intervalMs: 60_000);
        d.TakeDueMessage(T0);
        Assert.Null(d.TakeDueMessage(At(1)));

        d.StartProduction(At(2));
        Assert.NotNull(d.TakeDueMessage(At(2)));
    }

    [Fact]
    public void Does_not_burst_after_a_long_gap()
    {
        var d = NewDevice();
        d.TakeDueMessage(T0);

        Assert.NotNull(d.TakeDueMessage(At(30))); // 卡住 30 秒後只發一次
        Assert.Null(d.TakeDueMessage(At(30.5)));
    }

    // ---------- 發送開關 ----------

    [Fact]
    public void Disable_pauses_production_sends_one_offline_message_then_stops()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        d.TakeDueMessage(T0);

        Assert.True(d.PowerOff(At(7)));
        Assert.False(d.PublishEnabled);
        Assert.Equal(ProductionState.Paused, d.State);
        Assert.Equal(7, d.PartCountAt(At(100)));

        var offline = d.TakeDueMessage(At(7));
        Assert.NotNull(offline);
        Assert.False(offline.IsConnected);
        Assert.Equal(7, offline.Controller.PartCount);

        Assert.Null(d.TakeDueMessage(At(8)));
        Assert.Null(d.TakeDueMessage(At(3600)));
    }

    [Fact]
    public void Cannot_start_while_publishing_is_disabled()
    {
        var d = NewDevice();
        d.PowerOff(T0);

        Assert.False(d.StartProduction(At(1)));
        Assert.Equal(ProductionState.Idle, d.State);
    }

    [Fact]
    public void Stop_still_works_while_publishing_is_disabled()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        d.PowerOff(At(5));

        Assert.True(d.FinishProduction(At(6)));
        Assert.Equal(0, d.PartCountAt(At(6)));
    }

    [Fact]
    public void Enable_resumes_publishing_without_changing_state()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        d.PowerOff(At(4));
        d.TakeDueMessage(At(4));

        Assert.True(d.PowerOn(At(10)));
        Assert.Equal(ProductionState.Paused, d.State);
        var payload = d.TakeDueMessage(At(10));
        Assert.NotNull(payload);
        Assert.Equal(4, payload.Controller.PartCount);
    }

    [Fact]
    public void Enable_before_offline_message_is_sent_cancels_it()
    {
        var d = NewDevice();
        d.TakeDueMessage(T0);
        d.PowerOff(At(1));
        d.PowerOn(At(1));

        // 持續依間隔發送（若仍是「只送一次離線訊息」模式，第二次會是 null）
        Assert.NotNull(d.TakeDueMessage(At(1)));
        Assert.NotNull(d.TakeDueMessage(At(2)));
    }

    [Fact]
    public void Toggling_publishing_to_same_value_is_ignored()
    {
        var d = NewDevice();
        Assert.False(d.PowerOn(T0));
        Assert.True(d.PowerOff(T0));
        Assert.False(d.PowerOff(T0));
    }

    // ---------- 待機 / 暫停時固定的欄位 ----------

    [Fact]
    public void Idle_device_keeps_operating_mode_and_cycle_time_fixed()
    {
        var d = NewDevice();
        var first = d.TakeDueMessage(T0)!.Controller;

        for (var i = 1; i <= 30; i++)
        {
            var c = d.TakeDueMessage(At(i))!.Controller;
            Assert.Equal(first.OperatingMode, c.OperatingMode);
            Assert.Equal(first.CycleTime, c.CycleTime);
        }
    }

    [Fact]
    public void Paused_device_keeps_the_last_running_values()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        for (var i = 0; i < 5; i++) d.TakeDueMessage(At(i));
        var lastRunning = d.TakeDueMessage(At(5))!.Controller;

        d.PauseProduction(At(5.5));
        for (var i = 6; i <= 20; i++)
        {
            var c = d.TakeDueMessage(At(i))!.Controller;
            Assert.Equal(lastRunning.OperatingMode, c.OperatingMode);
            Assert.Equal(lastRunning.CycleTime, c.CycleTime);
        }
    }

    [Fact]
    public void Running_device_varies_cycle_time()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        var cycles = Enumerable.Range(0, 30).Select(i => d.TakeDueMessage(At(i))!.Controller.CycleTime).Distinct();
        Assert.True(cycles.Count() > 1); // 隨機 10～600 秒，30 次全部相同的機率可忽略
    }

    // ---------- 警報、程式名稱與 Topic ----------

    [Fact]
    public void Alarm_never_occurs_by_itself()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        for (var i = 0; i < 1000; i++)
        {
            var c = d.TakeDueMessage(At(i))!.Controller;
            Assert.False(c.AlarmStatus);
            Assert.Equal("", c.AlarmHistory);
        }
    }

    [Fact]
    public void Raised_alarm_stays_until_cleared_without_stopping_production()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        d.TakeDueMessage(T0);

        Assert.True(d.RaiseAlarm(AlarmType.Find("2001")!, At(2.5)));
        var raised = d.TakeDueMessage(At(2.5))!.Controller; // 立即發送
        Assert.True(raised.AlarmStatus);
        Assert.Equal("2026-01-01 16:00:02.000| 2001| EX |  DOOR OPEN", raised.AlarmHistory); // 台灣時間，毫秒固定為 .000
        Assert.Equal(2, raised.OperatingStatus);

        for (var i = 3; i <= 60; i++)
        {
            var c = d.TakeDueMessage(At(i))!.Controller;
            Assert.True(c.AlarmStatus);
            Assert.Equal(raised.AlarmHistory, c.AlarmHistory); // 時間不變，下游才能去重
            Assert.Equal(i, c.PartCount);
        }

        Assert.True(d.ClearAlarm(At(60.5)));
        var cleared = d.TakeDueMessage(At(60.5))!.Controller;
        Assert.False(cleared.AlarmStatus);
        Assert.Equal(raised.AlarmHistory, cleared.AlarmHistory);
        Assert.False(d.ClearAlarm(At(61)));
    }

    [Fact]
    public void Alarm_can_be_raised_when_idle_and_replaced_but_not_when_powered_off()
    {
        var d = NewDevice();
        Assert.True(d.RaiseAlarm(AlarmType.Find("3001")!, At(1)));
        Assert.False(d.RaiseAlarm(AlarmType.Find("3001")!, At(2)));
        Assert.Equal("2026-01-01 16:00:01.000| 3001| PS | 找不到加工程式", d.TakeDueMessage(At(2))!.Controller.AlarmHistory);

        Assert.True(d.RaiseAlarm(AlarmType.Find("2002")!, At(3)));
        Assert.Equal("2002", d.ActiveAlarm!.Code);
        Assert.Equal(ProductionState.Idle, d.State);

        d.ClearAlarm(At(4));
        d.PowerOff(At(5));
        Assert.False(d.RaiseAlarm(AlarmType.Find("2001")!, At(6)));
        Assert.Null(d.ActiveAlarm);
    }

    [Fact]
    public void Alarm_entry_matches_real_device_format()
    {
        var at = new DateTimeOffset(2026, 1, 1, 2, 0, 0, 450, TimeSpan.Zero); // 台灣時間 10:00:00.450
        Assert.Equal("2026-01-01 10:00:00.000| 2003| EX |  SPINDLE OVERHEAT", Entry("2003"));
        Assert.Equal("2026-01-01 10:00:00.000| 3001| PS | 找不到加工程式", Entry("3001"));
        Assert.Equal("2026-01-01 10:00:00.000| 4001| OT | X 軸超出正向行程", Entry("4001"));

        string Entry(string code)
        {
            var alarm = AlarmType.Find(code)!;
            return new AlarmRecord(at, alarm.Code, alarm.Level, alarm.Message).ToLogEntry();
        }
    }

    [Fact]
    public void Alarm_history_appends_newest_last()
    {
        var d = NewDevice();
        d.RaiseAlarm(AlarmType.Find("2001")!, At(1.5));
        d.ClearAlarm(At(2));
        d.RaiseAlarm(AlarmType.Find("2001")!, At(3)); // 同一警報碼再次發生，也是新的一筆
        d.RaiseAlarm(AlarmType.Find("3001")!, At(4)); // 換成另一個警報

        Assert.Equal(
            "2026-01-01 16:00:01.000| 2001| EX |  DOOR OPEN;" +
            "2026-01-01 16:00:03.000| 2001| EX |  DOOR OPEN;" +
            "2026-01-01 16:00:04.000| 3001| PS | 找不到加工程式",
            d.TakeDueMessage(At(4))!.Controller.AlarmHistory);
    }

    [Fact]
    public void Alarm_history_keeps_latest_ten_and_drops_oldest()
    {
        var d = NewDevice();
        for (var i = 1; i <= Device.MaxAlarmHistory + 2; i++)
        {
            d.RaiseAlarm(AlarmType.Find("2001")!, At(i));
            d.ClearAlarm(At(i + 0.5));
        }

        var entries = d.TakeDueMessage(At(60))!.Controller.AlarmHistory.Split(';');
        Assert.Equal(10, entries.Length);
        Assert.StartsWith("2026-01-01 16:00:03.000|", entries[0]);  // 第 1、2 筆已排除，最舊的在最前面
        Assert.StartsWith("2026-01-01 16:00:12.000|", entries[^1]); // 最新的在最後面
    }

    [Fact]
    public void Alarm_history_with_multiple_entries_survives_save_and_restore()
    {
        var d = NewDevice();
        d.RaiseAlarm(AlarmType.Find("2001")!, At(1));
        d.RaiseAlarm(AlarmType.Find("2002")!, At(2));
        var history = d.TakeDueMessage(At(2))!.Controller.AlarmHistory;

        var restored = Device.Restore(d.ToDefinition(At(3)), Signals, At(3));
        Assert.Equal(history, restored.TakeDueMessage(At(3))!.Controller.AlarmHistory);

        // 還原後再發生的警報，接在原本紀錄的後面
        restored.RaiseAlarm(AlarmType.Find("3001")!, At(4));
        Assert.Equal(history + ";2026-01-01 16:00:04.000| 3001| PS | 找不到加工程式",
            restored.TakeDueMessage(At(4))!.Controller.AlarmHistory);
    }

    [Fact]
    public void Restore_drops_old_simulator_formats_and_keeps_latest_ten()
    {
        var entries = Enumerable.Range(0, 12).Select(i => $"2026-01-01 16:00:{i:00}.000| 2001| EX |  DOOR OPEN").ToList();
        var def = NewDevice().ToDefinition(T0);
        // 舊版模擬器的格式：沒有時間與等級，或是沒有空白的 FAULT / WARNING
        def.Alarms = [.. AlarmRecord.ParseHistory("1001 主軸過載;2026-01-01 15:00:00.500|1001|FAULT|主軸過載;" + string.Join(';', entries))];

        var c = Device.Restore(def, Signals, T0).TakeDueMessage(T0)!.Controller;
        Assert.Equal(string.Join(';', entries.Skip(2)), c.AlarmHistory);
    }

    [Fact]
    public void Alarm_codes_are_unique_and_unknown_code_is_not_found()
    {
        Assert.Equal(AlarmType.All.Count, AlarmType.All.Select(a => a.Code).Distinct().Count());
        Assert.Null(AlarmType.Find("9999"));
        Assert.Null(AlarmType.Find(null));
    }

    [Fact]
    public void Program_stays_the_same_through_pause_and_resume()
    {
        var d = NewDevice();
        d.StartProduction(T0);
        var program = d.TakeDueMessage(T0)!.Controller.Program;
        Assert.Matches(@"^O\d{4}$", program);

        d.PauseProduction(At(1));
        Assert.Equal(program, d.TakeDueMessage(At(1))!.Controller.Program);
        d.StartProduction(At(2));
        Assert.Equal(program, d.TakeDueMessage(At(2))!.Controller.Program);
    }

    [Fact]
    public void Controller_stays_connected_while_publishing()
    {
        var d = NewDevice();
        Assert.All(Enumerable.Range(0, 200), i => Assert.True(d.TakeDueMessage(At(i))!.IsConnected));
    }

    [Fact]
    public void Messages_cover_all_itri_topics()
    {
        var d = NewDevice();
        var topics = TopicMessageBuilder.BuildItriCncMessages(d.Settings.Name, d.TakeDueMessage(T0)!, d.Settings.TopicPrefix)
            .Select(m => m.topic);

        string[] expected =
        [
            "IsConnected", "controller/operatingmode", "controller/operatingstatus", "controller/partcount",
            "controller/operationtime", "controller/cycletime", "controller/runtime", "controller/alarmstatus",
            "controller/log/alarmhistory", "controller/program", "controller/currentblock"
        ];
        Assert.Equal(expected.Select(t => $"factory/line1/CNC-01/{t}"), topics);
    }

    // ---------- 累計時間與 NC code ----------

    [Fact]
    public void Operation_time_grows_only_while_running_and_survives_stop()
    {
        var d = NewDevice();
        Assert.Equal(TimeSpan.Zero, d.OperationTimeAt(At(10)));

        d.StartProduction(At(10));
        Assert.Equal(TimeSpan.FromSeconds(5), d.OperationTimeAt(At(15)));
        d.PauseProduction(At(15));
        Assert.Equal(TimeSpan.FromSeconds(5), d.OperationTimeAt(At(100)));
        d.StartProduction(At(100));
        d.FinishProduction(At(103)); // 生產中直接結束也要計入
        Assert.Equal(TimeSpan.FromSeconds(8), d.OperationTimeAt(At(200)));
        Assert.Equal(TimeSpan.FromSeconds(200), d.RuntimeAt(At(200)));
    }

    [Fact]
    public void Runtime_stops_while_publishing_is_disabled()
    {
        var d = NewDevice();
        d.PowerOff(At(10));
        Assert.Equal(TimeSpan.FromSeconds(10), d.RuntimeAt(At(50)));
        d.PowerOn(At(50));
        Assert.Equal(TimeSpan.FromSeconds(15), d.RuntimeAt(At(55)));
    }

    [Fact]
    public void Accumulated_times_survive_restart_without_counting_downtime()
    {
        var d = NewDevice();
        d.StartProduction(At(10));

        var restored = Device.Restore(d.ToDefinition(At(30)), Signals, At(1000));
        Assert.Equal(TimeSpan.FromSeconds(30), restored.RuntimeAt(At(1000)));
        Assert.Equal(TimeSpan.FromSeconds(20), restored.OperationTimeAt(At(1000)));

        var c = restored.TakeDueMessage(At(1002.5))!.Controller; // 發送時取整數秒
        Assert.Equal(TimeSpan.FromSeconds(32), c.Runtime);
        Assert.Equal(TimeSpan.FromSeconds(22), c.OperationTime);
    }

    [Fact]
    public void Current_block_advances_while_running_and_is_held_when_paused()
    {
        var d = NewDevice();
        Assert.Equal("", d.TakeDueMessage(T0)!.Controller.CurrentBlock);

        d.StartProduction(At(1));
        var first = d.TakeDueMessage(At(1))!.Controller.CurrentBlock;
        var second = d.TakeDueMessage(At(2))!.Controller.CurrentBlock;
        Assert.NotEqual("", first);
        Assert.NotEqual(first, second);

        d.PauseProduction(At(2.5));
        Assert.Equal(second, d.TakeDueMessage(At(3))!.Controller.CurrentBlock);
        Assert.Equal(second, d.TakeDueMessage(At(9))!.Controller.CurrentBlock);

        d.FinishProduction(At(10));
        Assert.Equal("", d.TakeDueMessage(At(10))!.Controller.CurrentBlock);
    }

    // ---------- 存檔與還原 ----------

    [Fact]
    public void ToDefinition_stores_current_count_and_maps_default_broker_to_null()
    {
        var d = NewDevice();
        d.StartProduction(T0);

        var def = d.ToDefinition(At(5.7));
        Assert.Equal(5, def.PartCount);
        Assert.Equal(ProductionState.Running, def.State);
        Assert.Null(def.BrokerId);
        Assert.True(def.PublishEnabled);
        Assert.Equal(T0, def.CreatedAt);
    }

    [Fact]
    public void Restore_resumes_running_device_from_restart_time()
    {
        var def = new DeviceDefinition
        {
            Id = Guid.NewGuid(), Name = "CNC-09", TopicPrefix = "p", BrokerId = OtherBroker,
            IntervalMs = 2000, State = ProductionState.Running, PartCount = 5, CreatedAt = T0
        };

        var restartAt = At(1000);
        var d = Device.Restore(def, Signals, restartAt);

        Assert.Equal(OtherBroker, d.Settings.BrokerId);
        Assert.Equal(ProductionState.Running, d.State);
        Assert.Equal(5, d.PartCountAt(restartAt));     // 停機期間不計
        Assert.Equal(6, d.PartCountAt(At(1003)));      // 間隔 2 秒，3 秒後多 1 件
        Assert.NotNull(d.TakeDueMessage(restartAt));   // 重啟後立即發送
    }

    [Fact]
    public void Restore_keeps_publishing_disabled_without_resending_offline_message()
    {
        var def = new DeviceDefinition
        {
            Id = Guid.NewGuid(), Name = "CNC-10", TopicPrefix = "p", IntervalMs = 1000,
            State = ProductionState.Paused, PartCount = 3, PublishEnabled = false, CreatedAt = T0
        };

        var d = Device.Restore(def, Signals, T0);
        Assert.False(d.PublishEnabled);
        Assert.Null(d.TakeDueMessage(T0));
    }

    [Fact]
    public void Legacy_definition_without_publish_flag_defaults_to_enabled()
    {
        var def = System.Text.Json.JsonSerializer.Deserialize<DeviceDefinition>(
            """{"id":"22222222-2222-2222-2222-222222222222","name":"OLD","topicPrefix":"t","intervalMs":1000,"partCount":0}""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        var d = Device.Restore(def, Signals, T0);
        Assert.True(d.PublishEnabled);

        // 舊版資料也沒有 program、alarmHistory：程式名稱重新產生，警報視為尚未發生過
        var c = d.TakeDueMessage(T0)!.Controller;
        Assert.Matches(@"^O\d{4}$", c.Program);
        Assert.Equal("", c.AlarmHistory);
    }

    [Fact]
    public void Program_and_alarm_survive_save_and_restore()
    {
        const string history = "2026-01-01 16:00:00.000| 2001| EX |  DOOR OPEN";
        var def = new DeviceDefinition
        {
            Id = Guid.NewGuid(), Name = "CNC-11", TopicPrefix = "p", IntervalMs = 1000, State = ProductionState.Paused,
            Program = "O1234", Alarms = [.. AlarmRecord.ParseHistory(history)], ActiveAlarmCode = "2001", CreatedAt = T0
        };

        var saved = Device.Restore(def, Signals, T0).ToDefinition(At(1));
        Assert.Equal("O1234", saved.Program);
        Assert.Equal(history, AlarmRecord.ToHistory(saved.Alarms));
        Assert.Equal("2001", saved.ActiveAlarmCode);

        var c = Device.Restore(saved, Signals, At(2)).TakeDueMessage(At(2))!.Controller;
        Assert.Equal("O1234", c.Program);
        Assert.Equal(history, c.AlarmHistory);
        Assert.True(c.AlarmStatus);
    }

    [Fact]
    public void Legacy_alarm_text_is_dropped_on_restore()
    {
        var def = NewDevice().ToDefinition(T0);
        def.Alarms = [.. AlarmRecord.ParseHistory("1001 主軸過載")];

        var c = Device.Restore(def, Signals, T0).TakeDueMessage(T0)!.Controller;
        Assert.Equal("", c.AlarmHistory);
        Assert.False(c.AlarmStatus);
    }

    // ---------- 編輯 ----------

    [Fact]
    public void Reconfigure_changes_topic_but_keeps_production_state()
    {
        var d = NewDevice(intervalMs: 60_000);
        d.StartProduction(T0);
        d.TakeDueMessage(T0);

        d.Reconfigure(new DeviceSettings("CNC-99", "factory/line2", OtherBroker, 2000), At(3));

        Assert.Equal("factory/line2/CNC-99", d.Settings.BaseTopic);
        Assert.Equal(OtherBroker, d.Settings.BrokerId);
        Assert.Equal(ProductionState.Running, d.State);
        Assert.Equal(0, d.PartCountAt(At(3))); // 未滿一個間隔
        Assert.NotNull(d.TakeDueMessage(At(3))); // 用新的 Topic 立即發送
    }

    [Fact]
    public void Invalid_reconfigure_leaves_device_unchanged()
    {
        var d = NewDevice();

        Assert.Throws<DeviceValidationException>(() =>
            d.Reconfigure(new DeviceSettings("bad/name", "x", OtherBroker, 1000), T0));
        Assert.Equal("factory/line1/CNC-01", d.Settings.BaseTopic);
        Assert.Equal(Device.DefaultBrokerId, d.Settings.BrokerId);
    }

    // ---------- 發送結果 ----------

    [Fact]
    public void Failed_publish_records_error_without_updating_last_published_time()
    {
        var d = NewDevice();
        var data = d.TakeDueMessage(T0)!;

        d.RecordPublish(data, At(1), null);
        d.RecordPublish(data, At(2), "MQTT 尚未連線");

        Assert.Equal(At(1), d.LastPublishedAt);
        Assert.Equal("MQTT 尚未連線", d.LastError);
    }

    [Fact]
    public void Disable_clears_previous_error()
    {
        var d = NewDevice();
        d.RecordPublish(d.TakeDueMessage(T0)!, T0, "發送失敗");

        d.PowerOff(At(1));
        Assert.Null(d.LastError);
    }
}
