using System.Text.Json;
using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using MqttBrokerManagement;

namespace EnergyMeterSimulator.Tests;

public class EnergyMeterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly EnergyMeterSettings Settings = new("meter-01", "factory/line1/finder", Guid.Empty, 3000, 220, 10, 1.5, false);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    private static EnergyMeter NewMeter(LoadState state = LoadState.Standby, bool reversed = false, double energy = 100)
    {
        var meter = EnergyMeter.Create(Settings with { Reversed = reversed }, energy, T0);
        meter.SwitchTo(state, T0);
        return meter;
    }

    [Fact]
    public void Create_normalizes_topic_and_publishes_immediately()
    {
        var meter = EnergyMeter.Create(Settings with { Name = " meter-01 ", TopicPrefix = " /factory/line1/finder/ " }, 12.5, T0);

        Assert.Equal("factory/line1/finder/meter-01", meter.Settings.Topic);
        Assert.Equal(LoadState.Standby, meter.State);
        Assert.Equal(12.5, meter.TakeDueMessage(T0)!.TotalEnergy);
    }

    [Fact]
    public void Validate_rejects_invalid_settings()
    {
        Assert.Null(EnergyMeter.GetValidationError(Settings));
        EnergyMeterSettings[] invalid =
        [
            Settings with { Name = " " },
            Settings with { Name = "a/b" },
            Settings with { TopicPrefix = "dev/#" },
            Settings with { IntervalMs = 999 },
            Settings with { Voltage = 0 },
            Settings with { Voltage = double.NaN },
            Settings with { RunningCurrent = 0 },
            Settings with { RunningCurrent = 100.1 },
            Settings with { StandbyCurrent = -1 },
            Settings with { StandbyCurrent = double.NaN },
            Settings with { StandbyCurrent = 11 }
        ];
        Assert.All(invalid, s =>
        {
            Assert.NotNull(EnergyMeter.GetValidationError(s));
            Assert.Throws<EnergyMeterValidationException>(() => EnergyMeter.Create(s, 0, T0));
        });
        Assert.Throws<EnergyMeterValidationException>(() => EnergyMeter.Create(Settings, double.NaN, T0));
    }

    [Fact]
    public void Payload_matches_finder_json_format()
    {
        var json = MqttPayload.Serialize(NewMeter(LoadState.Running).TakeDueMessage(T0)!);
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal(["ts", "voltage", "current", "powerConsumption", "powerFactor", "totalEnergy", "frequence"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2026-01-01T08:00:00.0000000+00:00", root.GetProperty("ts").GetString());
    }

    [Theory]
    [InlineData(LoadState.Running, 1500, 10000)]
    [InlineData(LoadState.Standby, 1470, 1530)]
    [InlineData(LoadState.Off, 0, 0)]
    public void Readings_stay_in_range_and_power_is_consistent(LoadState state, double minMa, double maxMa)
    {
        var meter = NewMeter(state);
        for (var i = 0; i < 500; i++)
        {
            var p = meter.TakeDueMessage(At(i * 3))!;
            Assert.InRange(p.Voltage, 214.9, 222.9);
            Assert.InRange(p.Current, minMa, maxMa);
            Assert.InRange(p.PowerFactor, 0, 1);
            Assert.Equal(p.Voltage * p.Current / 1000 * p.PowerFactor, p.PowerConsumption, 2.0);
            // 下游的髒值判斷：功率不可超過 電壓 × 電流 × 1.1
            Assert.True(p.PowerConsumption <= p.Voltage * p.Current / 1000 * 1.1);
        }
    }

    [Fact]
    public void Current_never_exceeds_meter_range()
    {
        var meter = EnergyMeter.Create(Settings with { RunningCurrent = 100 }, 0, T0);
        meter.SwitchTo(LoadState.Running, T0);
        for (var i = 0; i < 200; i++) Assert.True(meter.TakeDueMessage(At(i * 3))!.Current <= 100_000);
    }

    [Fact]
    public void Energy_equals_power_integrated_over_time()
    {
        var meter = NewMeter(LoadState.Running);
        var expected = 0.0;
        var previous = meter.TakeDueMessage(T0)!;
        for (var i = 1; i <= 1200; i++)
        {
            var p = meter.TakeDueMessage(At(i * 3))!;
            expected += (previous.PowerConsumption + p.PowerConsumption) / 2 * 3 / 3_600_000;
            Assert.True(p.TotalEnergy > previous.TotalEnergy);
            previous = p;
        }
        Assert.Equal(expected, previous.TotalEnergy - 100, expected * 0.01);
    }

    [Fact]
    public void Reversed_meter_reports_negative_power_and_decreasing_energy()
    {
        var meter = NewMeter(LoadState.Running, reversed: true);
        var first = meter.TakeDueMessage(T0)!;
        var second = meter.TakeDueMessage(At(3))!;

        Assert.True(first.Current > 0 && first.PowerConsumption < 0 && first.PowerFactor < 0);
        Assert.True(second.TotalEnergy < first.TotalEnergy);
    }

    [Fact]
    public void Off_keeps_publishing_with_constant_energy()
    {
        var meter = NewMeter(LoadState.Running);
        meter.SwitchTo(LoadState.Off, At(60));
        var first = meter.TakeDueMessage(At(60))!;
        var later = meter.TakeDueMessage(At(3600))!;

        Assert.Equal(0, later.PowerConsumption);
        Assert.Equal(first.TotalEnergy, later.TotalEnergy);
        Assert.True(first.TotalEnergy > 100);
    }

    [Fact]
    public void Disconnected_meter_stops_publishing_but_keeps_counting()
    {
        var meter = NewMeter(LoadState.Running);
        var start = meter.ToDefinition(T0);
        meter.Disconnect(At(1));
        Assert.Null(meter.TakeDueMessage(At(600)));

        meter.Reconnect(At(3600));
        // 斷線期間的用電與持續發送的電流環相同
        var online = EnergyMeter.Restore(start, T0);
        for (var i = 0; i < 1200; i++) online.TakeDueMessage(At(i * 3));
        Assert.Equal(online.EnergyAt(At(3600)), meter.TakeDueMessage(At(3600))!.TotalEnergy, 0.005);
    }

    [Fact]
    public void Schedule_keeps_cadence_and_does_not_catch_up()
    {
        var meter = NewMeter();
        Assert.NotNull(meter.TakeDueMessage(T0));
        Assert.Null(meter.TakeDueMessage(At(2.9)));
        Assert.NotNull(meter.TakeDueMessage(At(3.1)));
        Assert.NotNull(meter.TakeDueMessage(At(6)));   // 延遲不累積
        Assert.NotNull(meter.TakeDueMessage(At(100))); // 卡住很久後只送一次
        Assert.Null(meter.TakeDueMessage(At(101)));
    }

    [Fact]
    public void Switching_state_publishes_immediately_and_is_idempotent()
    {
        var meter = NewMeter();
        meter.TakeDueMessage(T0);
        Assert.True(meter.SwitchTo(LoadState.Running, At(1)));
        Assert.NotNull(meter.TakeDueMessage(At(1)));
        Assert.False(meter.SwitchTo(LoadState.Running, At(2)));
        Assert.Null(meter.TakeDueMessage(At(2)));
    }

    [Fact]
    public void Restore_keeps_settings_and_excludes_downtime()
    {
        var meter = NewMeter(LoadState.Running, reversed: true);
        meter.Disconnect(At(10));
        var def = meter.ToDefinition(At(60));
        var restored = EnergyMeter.Restore(def, At(86400));

        Assert.Equal(meter.Id, restored.Id);
        Assert.Equal(meter.Settings, restored.Settings);
        Assert.Equal(LoadState.Running, restored.State);
        Assert.False(restored.PublishEnabled);
        Assert.Equal(def.TotalEnergy, restored.EnergyAt(At(86400)));
    }

    [Fact]
    public void Reconfigure_keeps_energy_and_state()
    {
        var meter = NewMeter(LoadState.Running);
        var before = meter.EnergyAt(At(60));
        meter.Reconfigure(Settings with { Name = "meter-02", RunningCurrent = 50 }, At(60));

        Assert.Equal("factory/line1/finder/meter-02", meter.Settings.Topic);
        Assert.Equal(LoadState.Running, meter.State);
        Assert.Equal(before, meter.EnergyAt(At(60)), 1e-9);
        Assert.True(Enumerable.Range(20, 100).Max(i => meter.TakeDueMessage(At(i * 3))!.Current) > 40_000);
    }

    [Fact]
    public void History_keeps_last_five_minutes_of_successful_publishes()
    {
        var meter = NewMeter(LoadState.Running);
        Assert.Empty(meter.History);

        FinderPayload last = null!;
        for (var i = 0; i <= 200; i++) // 3 秒一筆，共 10 分鐘
        {
            last = meter.TakeDueMessage(At(i * 3))!;
            meter.RecordPublish(last, At(i * 3), null);
        }
        Assert.Equal(101, meter.History.Count);
        Assert.Equal(At(300), meter.History[0].At);
        Assert.Equal(new CurrentSample(At(600), last.Current / 1000, last.PowerConsumption), meter.History[^1]);

        var before = meter.History;
        meter.RecordPublish(last, At(603), "MQTT 尚未連線"); // 發送失敗不列入
        Assert.Same(before, meter.History);

        meter.RecordPublish(last, At(2000), null); // 中斷很久後，舊資料全部移除
        Assert.Single(meter.History);
        Assert.Equal(101, before.Count);
    }

    [Fact]
    public void Same_meter_always_produces_same_readings()
    {
        var def = NewMeter(LoadState.Running).ToDefinition(T0);
        var a = EnergyMeter.Restore(def, T0);
        var b = EnergyMeter.Restore(def, T0);
        for (var i = 0; i < 200; i++) Assert.Equal(a.TakeDueMessage(At(i * 3)), b.TakeDueMessage(At(i * 3)));
    }

    [Fact]
    public void Different_meters_have_different_cycle_length_and_start_position()
    {
        var loads = Enumerable.Range(1, 18).Select(i => new MachineLoad(MeterId(i))).ToList();

        Assert.All(loads, l => Assert.InRange(l.CycleSeconds, 80, 242));
        Assert.True(loads.Select(l => Math.Round(l.CycleSeconds)).Distinct().Count() >= 12);
        Assert.True(loads.Select(l => Math.Round(Amps(l, 0), 1)).Distinct().Count() >= 5);
    }

    [Fact]
    public void Running_current_follows_repeating_machining_cycle()
    {
        for (var n = 1; n <= 18; n++)
        {
            var load = new MachineLoad(MeterId(n));
            var cycle = Enumerable.Range(0, (int)load.CycleSeconds).Select(t => Amps(load, t)).ToList();

            Assert.True(cycle.Max() > 9.5);  // 粗加工接近最大電流
            Assert.True(cycle.Min() < 2.5);  // 上下料接近待機
            for (var t = 0; t < cycle.Count; t++)
                Assert.Equal(cycle[t], Amps(load, t + load.CycleSeconds * 7), 0.7); // 只有切削力的起伏不同
        }
    }

    [Fact]
    public void Power_factor_rises_with_load_and_voltage_drops()
    {
        var load = new MachineLoad(MeterId(1));
        var cutting = Enumerable.Range(0, (int)load.CycleSeconds)
            .Select(t => load.Read(Settings, LoadState.Running, T0, TimeSpan.FromSeconds(t))).MaxBy(r => r.Current);
        var standby = load.Read(Settings, LoadState.Standby, T0, TimeSpan.Zero);

        Assert.True(cutting.PowerFactor > 0.85 && standby.PowerFactor < 0.6);
        Assert.True(cutting.Voltage < standby.Voltage);
    }

    private static Guid MeterId(int n) => new(n, 0, 0, new byte[8]);

    private static double Amps(MachineLoad load, double seconds) =>
        load.Read(Settings, LoadState.Running, T0, TimeSpan.FromSeconds(seconds)).Current;

    [Theory]
    [InlineData("/factory/line1/", "factory/line1/finder")]
    [InlineData(null, "finder")]
    public void Default_prefix_is_derived_from_broker_prefix(string? brokerPrefix, string expected) =>
        Assert.Equal(expected, EnergyMeterManager.DefaultPrefix(brokerPrefix));
}
