using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace PlcSimulator.Tests;

public class CncTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static PlcSettings Settings(params PlcTag[] tags) =>
        new("cnc-01", "factory/plc", Guid.Empty, 1000, tags, PlcCategory.Fanuc);

    private static Plc NewFanuc() => Plc.Create(Settings([.. PlcManager.DefaultTagsOf(PlcCategory.Fanuc)]), T0);

    private static object Value(Plc plc, string name) => plc.CurrentValues.Single(v => v.Name == name).Value;

    private static decimal Number(Plc plc, string name) => (decimal)Value(plc, name);

    /// <summary>從 T0 之後的第 from 秒執行到第 to 秒</summary>
    private static void Run(Plc plc, int from, int to)
    {
        for (var i = from; i <= to; i++) plc.TakeDueMessage(T0.AddSeconds(i));
    }

    // ---------- 設定驗證 ----------

    [Theory]
    [InlineData("F0.7", PlcDataType.Bool, null)]
    [InlineData("g8.4", PlcDataType.Bool, null)]
    [InlineData("D100", PlcDataType.Int32, null)]
    [InlineData("", PlcDataType.Bool, null)]
    [InlineData("M0", PlcDataType.Bool, "要指定位元")]
    [InlineData("R100.8", PlcDataType.Bool, "不是 PMC 位址")]
    [InlineData("DB1.DBW0", PlcDataType.Int16, "不是 PMC 位址")]
    [InlineData("D100.0", PlcDataType.Int16, "不可指定位元")]
    public void Pmc_addresses_are_checked(string address, PlcDataType type, string? expected)
    {
        var error = Plc.GetValidationError(Settings(new PlcTag("A", address, type)));
        if (expected is null) Assert.Null(error);
        else Assert.Contains(expected, error);
    }

    [Fact]
    public void Generic_plcs_accept_any_address_but_no_linked_tags()
    {
        var generic = Settings(new PlcTag("A", "DB1.DBW0")) with { Category = PlcCategory.Generic };
        Assert.Null(Plc.GetValidationError(generic));
        Assert.Contains("只有 FANUC", Plc.GetValidationError(generic with { Tags = [.. PlcManager.DefaultTagsOf(PlcCategory.Fanuc)] }));
        Assert.Throws<PlcValidationException>(() => Plc.Create(generic, T0).SetCncState(CncState.Alarm));
    }

    [Fact]
    public void Linked_tags_need_a_signal_which_decides_the_type()
    {
        Assert.Contains("請選擇", Plc.GetValidationError(Settings(new PlcTag("A", Mode: PlcTagMode.Linked))));

        var plc = Plc.Create(Settings(new PlcTag("A", "f0.7", PlcDataType.Real, PlcTagMode.Linked, Signal: CncSignal.AutoOperation)), T0);

        Assert.Equal((PlcDataType.Bool, "F0.7"), (plc.Settings.Tags[0].DataType, plc.Settings.Tags[0].Address));
    }

    [Fact]
    public void Every_signal_returns_its_declared_type_in_every_state()
    {
        foreach (var state in Enum.GetValues<CncState>())
        {
            var cnc = new CncMachine(PlcCategory.Fanuc);
            cnc.Advance(10);
            cnc.SetState(state);
            foreach (var signal in Enum.GetValues<CncSignal>())
            {
                var expected = CncMachine.TypeOf(signal) switch
                {
                    PlcDataType.Bool => typeof(bool),
                    PlcDataType.String => typeof(string),
                    _ => typeof(decimal)
                };
                Assert.IsType(expected, cnc.ValueOf(signal));
            }
        }
    }

    [Fact]
    public void Category_cannot_be_changed()
    {
        var plc = Plc.Create(Settings(new PlcTag("A")), T0);
        Assert.Throws<PlcValidationException>(() =>
            plc.Reconfigure(plc.Settings with { Category = PlcCategory.Generic }, T0));
    }

    // ---------- 加工循環 ----------

    [Fact]
    public void Machining_moves_the_axes_at_the_reported_feed_rate()
    {
        var plc = NewFanuc();
        Run(plc, 0, 9); // 銑外框的 X 方向
        var x = Number(plc, "AbsoluteX");
        Run(plc, 10, 10);

        Assert.Equal("STRT", Value(plc, "RunStatus"));
        Assert.Equal(1800m, Number(plc, "FeedRate"));
        Assert.Equal(30m, Number(plc, "AbsoluteX") - x, 2); // 1800 mm/min = 每秒 30 mm
        Assert.Equal(-350m, Number(plc, "MachineX") - Number(plc, "AbsoluteX"));
        Assert.InRange(Number(plc, "SpindleSpeed"), 2985m, 3015m);
        Assert.InRange(Number(plc, "SpindleLoad"), 40m, 50m);
    }

    [Fact]
    public void Each_cycle_uses_all_tools_and_makes_one_part()
    {
        var plc = NewFanuc();
        var tools = new HashSet<decimal>();
        var seconds = (int)Math.Ceiling(CncMachine.CycleLength);
        for (var i = 0; i < seconds; i++)
        {
            plc.TakeDueMessage(T0.AddSeconds(i));
            tools.Add(Number(plc, "ToolNumber"));
            Assert.Equal(0m, Number(plc, "PartCount"));
        }
        Run(plc, seconds, seconds);

        Assert.Equal([1m, 2m, 3m], tools.Order());
        Assert.Equal(1m, Number(plc, "PartCount"));
        Assert.Equal((decimal)seconds, Number(plc, "OperationTime"));
    }

    [Fact]
    public void Intervals_longer_than_a_cycle_count_every_part()
    {
        var cnc = new CncMachine(PlcCategory.Fanuc);
        cnc.Advance(CncMachine.CycleLength * 3.5);
        Assert.Equal(3m, cnc.ValueOf(CncSignal.PartCount));
    }

    // ---------- 加工狀態 ----------

    [Fact]
    public void Feed_hold_freezes_the_axes_and_resumes_from_the_same_position()
    {
        var plc = NewFanuc();
        Run(plc, 0, 10);
        var x = Number(plc, "AbsoluteX");

        Assert.True(plc.SetCncState(CncState.FeedHold));
        Assert.False(plc.SetCncState(CncState.FeedHold));
        Run(plc, 11, 15);

        Assert.Equal(x, Number(plc, "AbsoluteX"));
        Assert.Equal(0m, Number(plc, "FeedRate"));
        Assert.True(Number(plc, "SpindleSpeed") > 0);
        Assert.Equal([true, false, true], new[] { "AutoOperation", "CycleStart", "FeedHold" }.Select(n => (bool)Value(plc, n)));

        plc.SetCncState(CncState.Machining);
        Run(plc, 16, 16);
        Assert.Equal(30m, Number(plc, "AbsoluteX") - x, 2);
    }

    [Theory]
    [InlineData(CncState.Alarm, "STOP", true, true, true, 9001)]
    [InlineData(CncState.EmergencyStop, "EMG", false, false, false, 0)]
    public void Alarm_and_emergency_stop_change_all_related_signals_at_once(
        CncState state, string status, bool auto, bool servo, bool emergencyStopReleased, int alarmNumber)
    {
        var plc = NewFanuc();
        Run(plc, 0, 10);
        var x = Number(plc, "AbsoluteX");
        plc.SetCncState(state);

        Assert.NotNull(plc.TakeDueMessage(T0.AddSeconds(10.2))); // 立即發送
        Assert.Equal(status, Value(plc, "RunStatus"));
        Assert.Equal(auto, Value(plc, "AutoOperation"));
        Assert.Equal(servo, Value(plc, "ServoReady"));
        Assert.Equal(emergencyStopReleased, Value(plc, "EmergencyStop"));
        Assert.Equal(state == CncState.Alarm, Value(plc, "Alarm"));
        Assert.Equal(alarmNumber, Number(plc, "AlarmNumber"));
        Assert.Equal((0m, 0m, x), (Number(plc, "SpindleSpeed"), Number(plc, "SpindleLoad"), Number(plc, "AbsoluteX")));

        plc.SetCncState(CncState.Machining); // 重新加工從頭開始
        Assert.Equal(0m, Number(plc, "CycleTime"));
    }

    [Fact]
    public void Idle_returns_home_with_the_spindle_stopped()
    {
        var plc = NewFanuc();
        Run(plc, 0, 10);
        plc.SetCncState(CncState.Idle);

        Assert.Equal("****", Value(plc, "RunStatus"));
        Assert.Equal((0m, 0m, 100m, 0m), (Number(plc, "AbsoluteX"), Number(plc, "AbsoluteY"), Number(plc, "AbsoluteZ"), Number(plc, "SpindleSpeed")));
        Assert.False((bool)Value(plc, "AutoOperation"));
    }

    [Fact]
    public void Stop_freezes_the_cycle_and_custom_tags_work_beside_linked_ones()
    {
        var plc = Plc.Create(Settings(
            new("Time", "", Mode: PlcTagMode.Linked, Signal: CncSignal.CycleTime),
            new("Count", "D1", PlcDataType.Int16, PlcTagMode.Increment)), T0);
        Run(plc, 0, 5);
        plc.SetRunning(false);
        Run(plc, 6, 9);
        plc.SetCncState(CncState.FeedHold); // 切換加工狀態不會讓其他點位多變化一次

        Assert.Equal([5m, 5m], plc.CurrentValues.Select(v => v.Value));
    }

    [Theory]
    [InlineData(PlcCategory.Fanuc, "SP9001 SSPA:01 MOTOR OVERHEAT")]
    [InlineData(PlcCategory.Mazak, "41 SPINDLE MALFUNCTION 1")]
    public void Active_alarm_is_available_without_alarm_tags(PlcCategory category, string expected)
    {
        var plc = Plc.Create(Settings(new PlcTag("A")) with { Category = category }, T0);
        Assert.Null(plc.ActiveAlarm);

        plc.SetCncState(CncState.Alarm);
        Assert.Equal(expected, plc.ActiveAlarm!.ToString());

        plc.SetCncState(CncState.Idle);
        Assert.Null(plc.ActiveAlarm);
    }

    [Fact]
    public void Alarm_can_be_chosen_switched_and_restored()
    {
        var plc = NewFanuc();
        plc.SetCncState(CncState.Alarm, "ot0500");
        Assert.Equal(("OT", 500m, "+ OVERTRAVEL (SOFT 1)"),
            (Value(plc, "AlarmType"), Number(plc, "AlarmNumber"), Value(plc, "AlarmMessage")));
        Assert.Equal("OT0500", Plc.Restore(plc.ToDefinition(), T0).ActiveAlarm!.Code);

        Assert.False(plc.SetCncState(CncState.Alarm)); // 不指定時維持原本的警報
        Assert.True(plc.SetCncState(CncState.Alarm, "PS0010"));
        Assert.Equal("PS0010 IMPROPER G-CODE", plc.ActiveAlarm!.ToString());

        Assert.Contains("SP9001", Assert.Throws<PlcValidationException>(() => plc.SetCncState(CncState.Alarm, "41")).Message);
        Assert.Throws<PlcValidationException>(() => plc.SetCncState(CncState.Idle, "PS0010"));
        Assert.Equal("PS0010", plc.ActiveAlarm!.Code);
    }

    [Fact]
    public void Old_alarm_files_without_a_code_use_the_default_alarm()
    {
        var plc = NewFanuc();
        plc.SetCncState(CncState.Alarm, "PS0010");
        var def = plc.ToDefinition();
        def.Cnc!.AlarmCode = null;
        Assert.Equal("SP9001", Plc.Restore(def, T0).ActiveAlarm!.Code);
    }

    // ---------- Mazak ----------

    [Fact]
    public void Mazak_uses_mtconnect_names_values_and_coordinates()
    {
        var plc = Plc.Create(Settings([.. PlcManager.DefaultTagsOf(PlcCategory.Mazak)]) with { Category = PlcCategory.Mazak }, T0);
        Run(plc, 0, 10);

        Assert.Equal(["ACTIVE", "AUTOMATIC", "ARMED", "NORMAL", "AVAILABLE"],
            new[] { "execution", "mode", "estop", "logic_cond", "avail" }.Select(n => Value(plc, n)));
        Assert.Equal(-350m, Number(plc, "Xabs") - Number(plc, "Xpos")); // Xabs 是機械座標、Xpos 是工件座標

        plc.SetCncState(CncState.FeedHold);
        Assert.Equal("FEED_HOLD", Value(plc, "execution"));
        plc.SetCncState(CncState.Alarm);
        Assert.Equal(("STOPPED", "FAULT", 41m), (Value(plc, "execution"), Value(plc, "logic_cond"), Number(plc, "alarm_number")));

        var restored = Plc.Restore(plc.ToDefinition(), T0);
        Assert.Equal((PlcCategory.Mazak, "STOPPED"), (restored.Settings.Category, Value(restored, "execution")));

        plc.SetCncState(CncState.EmergencyStop);
        Assert.Equal(("TRIGGERED", "FAULT", 3m, "EMERGENCY STOP"), // 手冊中緊急停止就是 3 號警報
            (Value(plc, "estop"), Value(plc, "logic_cond"), Number(plc, "alarm_number"), Value(plc, "alarm_message")));
        plc.SetCncState(CncState.Idle);
        Assert.Equal("READY", Value(plc, "execution"));
    }

    [Fact]
    public void Mazak_addresses_are_not_checked() =>
        Assert.Null(Plc.GetValidationError(Settings(new PlcTag("A", "DB1.DBW0")) with { Category = PlcCategory.Mazak }));

    // ---------- Siemens ----------

    [Theory]
    [InlineData(CncState.Machining, 3, 1, 0, 0)]
    [InlineData(CncState.FeedHold, 2, 2, 0, 0)]
    [InlineData(CncState.Alarm, 2, 2, 2, 25201)]
    [InlineData(CncState.EmergencyStop, 2, 2, 2, 3000)]
    [InlineData(CncState.Idle, 5, 0, 0, 0)]
    public void Sinumerik_status_codes_follow_the_state(CncState state, int program, int channel, int channelAlarm, int alarm)
    {
        var plc = Plc.Create(Settings([.. PlcManager.DefaultTagsOf(PlcCategory.Sinumerik)]) with { Category = PlcCategory.Sinumerik }, T0);
        Run(plc, 0, 10);
        plc.SetCncState(state);

        Assert.Equal([program, channel, channelAlarm, alarm],
            new[] { "progStatus", "chanStatus", "chanAlarm", "textIndex" }.Select(n => (int)Number(plc, n)));
        Assert.Equal(-350m, Number(plc, "actToolBasePos[1]") - Number(plc, "actToolEdgeCenterPos[1]"));
    }

    [Theory]
    [InlineData("M0.0", PlcDataType.Bool, true)]
    [InlineData("%i0.7", PlcDataType.Bool, true)]
    [InlineData("DB1.DBX0.0", PlcDataType.Bool, true)]
    [InlineData("MW20", PlcDataType.Int16, true)]
    [InlineData("DB10.DBW2", PlcDataType.Int16, true)]
    [InlineData("DB1.DBD4", PlcDataType.Real, true)]
    [InlineData("MD20", PlcDataType.Int32, true)]
    [InlineData("DB1.DBB10", PlcDataType.String, true)]
    [InlineData("", PlcDataType.Bool, true)]
    [InlineData("M0.8", PlcDataType.Bool, false)]
    [InlineData("M0", PlcDataType.Bool, false)]
    [InlineData("MW20", PlcDataType.Bool, false)]
    [InlineData("DB1.DBW2", PlcDataType.Real, false)]
    [InlineData("DB1.DBX0.0", PlcDataType.Int16, false)]
    [InlineData("DB0.DBW2", PlcDataType.Int16, false)]
    [InlineData("D100", PlcDataType.Int16, false)]
    public void S7_addresses_must_match_the_data_type(string address, PlcDataType type, bool valid)
    {
        var tag = new PlcTag("A", address, type, InitialValue: type == PlcDataType.Bool ? "false" : "0");
        Assert.Equal(valid, Plc.GetValidationError(Settings(tag) with { Category = PlcCategory.S7 }) is null);
    }

    [Fact]
    public void S7_is_a_plc_without_a_cnc_state()
    {
        var plc = Plc.Create(Settings([.. PlcManager.DefaultTagsOf(PlcCategory.S7)]) with { Category = PlcCategory.S7 }, T0);
        Assert.False(plc.Settings.IsCnc);
        Assert.Null(plc.CncState);
    }

    // ---------- 三菱、歐姆龍 ----------

    [Theory]
    [InlineData(CncState.Machining, null, "AUT", true, true, false, true)]
    [InlineData(CncState.FeedHold, null, "HLD", true, false, true, true)]
    [InlineData(CncState.Alarm, "P33", "BST", true, false, false, true)]
    [InlineData(CncState.Alarm, "S03 0052", "RDY", false, false, false, false)] // 伺服警報會關閉 SA 與 OP
    [InlineData(CncState.EmergencyStop, null, "EMG", false, false, false, false)]
    [InlineData(CncState.Idle, null, "RDY", false, false, false, true)]
    public void Mitsubishi_signals_follow_the_state(
        CncState state, string? alarm, string status, bool op, bool stl, bool spl, bool sa)
    {
        var plc = Plc.Create(Settings([.. PlcManager.DefaultTagsOf(PlcCategory.MitsubishiCnc)]) with { Category = PlcCategory.MitsubishiCnc }, T0);
        Run(plc, 0, 10);
        plc.SetCncState(state, alarm);

        Assert.Equal(new object?[] { status, op, stl, spl, sa },
            new[] { "RunStatus", "OP", "STL", "SPL", "SA" }.Select(n => Value(plc, n)));
    }

    [Theory]
    [InlineData(PlcCategory.Melsec, "M0", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Melsec, "x1a", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Melsec, "Y17", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Melsec, "D100.F", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Melsec, "D100", PlcDataType.Real, true)]
    [InlineData(PlcCategory.Melsec, "W1A", PlcDataType.Int16, true)]
    [InlineData(PlcCategory.Melsec, "ZR100", PlcDataType.Int32, true)]
    [InlineData(PlcCategory.Melsec, "", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Melsec, "D100", PlcDataType.Bool, false)]
    [InlineData(PlcCategory.Melsec, "D100.G", PlcDataType.Bool, false)]
    [InlineData(PlcCategory.Melsec, "M0", PlcDataType.Int16, false)]
    [InlineData(PlcCategory.Melsec, "M1A", PlcDataType.Bool, false)]
    [InlineData(PlcCategory.Melsec, "DB1.DBW2", PlcDataType.Int16, false)]
    [InlineData(PlcCategory.Sysmac, "0.00", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Sysmac, "CIO 1.03", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Sysmac, "w0.15", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Sysmac, "%D100.8", PlcDataType.Bool, true)]
    [InlineData(PlcCategory.Sysmac, "D100", PlcDataType.Real, true)]
    [InlineData(PlcCategory.Sysmac, "E0_100", PlcDataType.Int16, true)]
    [InlineData(PlcCategory.Sysmac, "W0.16", PlcDataType.Bool, false)]
    [InlineData(PlcCategory.Sysmac, "W0", PlcDataType.Bool, false)]
    [InlineData(PlcCategory.Sysmac, "W0.00", PlcDataType.Int16, false)]
    [InlineData(PlcCategory.Sysmac, "M0", PlcDataType.Int16, false)]
    public void Melsec_and_sysmac_addresses_must_match_the_data_type(PlcCategory category, string address, PlcDataType type, bool valid)
    {
        var tag = new PlcTag("A", address, type, InitialValue: type == PlcDataType.Bool ? "false" : "0");
        Assert.Equal(valid, Plc.GetValidationError(Settings(tag) with { Category = category }) is null);
    }

    [Fact]
    public void Default_tags_of_every_category_are_valid()
    {
        foreach (var category in Enum.GetValues<PlcCategory>())
            Assert.Null(Plc.GetValidationError(Settings([.. PlcManager.DefaultTagsOf(category)]) with { Category = category }));
    }

    // ---------- 存檔 ----------

    [Fact]
    public void Restore_continues_the_cycle_and_reconfigure_keeps_it()
    {
        var plc = NewFanuc();
        Run(plc, 0, 100);
        plc.SetCncState(CncState.FeedHold);
        string[] names = ["AbsoluteX", "AbsoluteY", "AbsoluteZ", "PartCount", "CycleTime", "OperationTime"];
        var expected = names.Select(n => Number(plc, n)).ToList();

        var restored = Plc.Restore(plc.ToDefinition(), T0);
        Assert.Equal(CncState.FeedHold, restored.CncState);
        Assert.Equal(expected, names.Select(n => Number(restored, n)));

        restored.Reconfigure(restored.Settings with { IntervalMs = 2000 }, T0);
        Assert.Equal(expected, names.Select(n => Number(restored, n)));
    }

    [Fact]
    public void Old_files_without_a_category_are_generic()
    {
        var plc = Plc.Restore(new PlcDefinition { Name = "old", Tags = [new("A", "DB1.DBW0")] }, T0);
        Assert.Equal(PlcCategory.Generic, plc.Settings.Category);
        Assert.Null(plc.CncState);
        Assert.Null(plc.ToDefinition().Cnc);
    }
}
