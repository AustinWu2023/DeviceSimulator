using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace PlcSimulator.Tests;

public class PlcTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly PlcTag Counter = new("Count", "D100", PlcDataType.Int16, PlcTagMode.Increment, "0", 0, 3);

    private static PlcSettings Settings(params PlcTag[] tags) => new("plc-01", "factory/plc", Guid.Empty, 1000, tags);

    private static object ValueOf(Plc plc, int index = 0) => plc.CurrentValues[index].Value;

    /// <summary>從 T0 開始每秒執行一次，回傳每次發送的第一個點位</summary>
    private static List<object?> Run(Plc plc, int seconds) =>
        [.. Enumerable.Range(0, seconds + 1).Select(i => plc.TakeDueMessage(T0.AddSeconds(i))?.Tags[0].Value)];

    // ---------- 設定驗證 ----------

    public static TheoryData<PlcTag, string> InvalidTags => new()
    {
        { new(" "), "請輸入點位名稱" },
        { new("A", DataType: PlcDataType.Int16, InitialValue: "32768"), "不符合型別" },
        { new("A", DataType: PlcDataType.Int32, InitialValue: "1.5"), "不符合型別" },
        { new("A", DataType: PlcDataType.Real, InitialValue: "abc"), "不符合型別" },
        { new("A", DataType: PlcDataType.Bool, InitialValue: "yes"), "不符合型別" },
        { new("A", DataType: PlcDataType.Bool, Mode: PlcTagMode.Increment), "不能使用此變化方式" },
        { new("A", DataType: PlcDataType.Int16, Mode: PlcTagMode.Toggle), "不能使用此變化方式" },
        { new("A", DataType: PlcDataType.String, Mode: PlcTagMode.Random), "不能使用此變化方式" },
        { new("A", Mode: PlcTagMode.Random, Min: 5, Max: 5), "下限需小於上限" },
        { new("A", Mode: PlcTagMode.Random, Min: 0, Max: 40000), "上下限不符合型別" },
        { new("A", Mode: PlcTagMode.Increment, Step: 0), "遞增量" },
        { new("A", Mode: PlcTagMode.Increment, InitialValue: "101"), "起始值需在上下限之間" },
        { new("A", new string('D', 51)), "位址不可超過" }
    };

    [Theory]
    [MemberData(nameof(InvalidTags))]
    public void Invalid_tags_are_rejected(PlcTag tag, string expected)
    {
        Assert.Contains(expected, Plc.GetValidationError(Settings(tag)));
        Assert.Throws<PlcValidationException>(() => Plc.Create(Settings(tag), T0));
    }

    [Fact]
    public void Invalid_plc_settings_are_rejected()
    {
        var ok = Settings(Counter);
        Assert.Null(Plc.GetValidationError(ok));
        Assert.NotNull(Plc.GetValidationError(ok with { Name = " " }));
        Assert.NotNull(Plc.GetValidationError(ok with { Name = "a/b" }));
        Assert.NotNull(Plc.GetValidationError(ok with { TopicPrefix = "a/#" }));
        Assert.NotNull(Plc.GetValidationError(ok with { IntervalMs = 999 }));
        Assert.Contains("至少", Plc.GetValidationError(Settings()));
        Assert.Contains("不可超過", Plc.GetValidationError(Settings([.. Enumerable.Range(0, 201).Select(i => new PlcTag($"T{i}"))])));
    }

    [Fact]
    public void Tag_names_and_addresses_must_be_unique_but_addresses_may_be_blank()
    {
        Assert.Contains("名稱「A」重複", Plc.GetValidationError(Settings(new("A"), new(" A "))));
        Assert.Contains("位址", Plc.GetValidationError(Settings(new("A", "D1"), new("B", "d1"))));
        Assert.Null(Plc.GetValidationError(Settings(new("A"), new("B"))));
    }

    [Fact]
    public void Sample_tags_are_valid() => Assert.Null(Plc.GetValidationError(Settings([.. PlcManager.DefaultTags])));

    // ---------- 數值變化 ----------

    [Fact]
    public void Increment_starts_at_the_initial_value_and_wraps_to_the_other_end()
    {
        Assert.Equal([0m, 1m, 2m, 3m, 0m, 1m], Run(Plc.Create(Settings(Counter), T0), 5));
        Assert.Equal([0m, 3m, 2m, 1m, 0m], Run(Plc.Create(Settings(Counter with { Step = -1 }), T0), 4));
    }

    [Fact]
    public void Real_increments_have_no_floating_point_error()
    {
        var plc = Plc.Create(Settings(new PlcTag("A", "", PlcDataType.Real, PlcTagMode.Increment, "0", 0, 100, 0.1m)), T0);
        Assert.Equal(0.3m, Run(plc, 3)[^1]);
    }

    [Fact]
    public void Toggle_flips_and_fixed_stays()
    {
        Assert.Equal([false, true, false],
            Run(Plc.Create(Settings(new PlcTag("A", "", PlcDataType.Bool, PlcTagMode.Toggle, "false")), T0), 2));
        Assert.Equal(["X", "X"], Run(Plc.Create(Settings(new PlcTag("A", "", PlcDataType.String, InitialValue: "X")), T0), 1));
    }

    [Fact]
    public void Random_values_stay_within_range_and_type()
    {
        var plc = Plc.Create(Settings(
            new("I", "", PlcDataType.Int16, PlcTagMode.Random, "", -2, 2),
            new("R", "", PlcDataType.Real, PlcTagMode.Random, "", 0.001m, 0.004m)), T0);
        var ints = new HashSet<decimal>();
        for (var i = 0; i < 1000; i++)
        {
            var tags = plc.TakeDueMessage(T0.AddSeconds(i))!.Tags;
            ints.Add((decimal)tags[0].Value);
            Assert.InRange((decimal)tags[1].Value, 0.001m, 0.004m);
        }
        Assert.Equal([-2m, -1m, 0m, 1m, 2m], ints.Order()); // 包含上下限
    }

    // ---------- 控制與排程 ----------

    [Fact]
    public void Stop_freezes_values_but_keeps_publishing()
    {
        var plc = Plc.Create(Settings(Counter), T0);
        Run(plc, 1);

        Assert.True(plc.SetRunning(false));
        Assert.False(plc.SetRunning(false));

        var message = plc.TakeDueMessage(T0.AddSeconds(1.2))!; // 狀態改變立即發送
        Assert.False(message.Running);
        Assert.Equal(1m, plc.TakeDueMessage(T0.AddSeconds(2))!.Tags[0].Value);

        plc.SetRunning(true);
        Assert.Equal(1m, plc.TakeDueMessage(T0.AddSeconds(2.2))!.Tags[0].Value); // 立即發送不會多跳一次
        Assert.Equal(2m, plc.TakeDueMessage(T0.AddSeconds(3))!.Tags[0].Value);
    }

    [Fact]
    public void Values_keep_changing_while_publishing_is_disabled()
    {
        var plc = Plc.Create(Settings(Counter), T0);
        plc.SetPublishing(false);
        Assert.All(Run(plc, 2), Assert.Null);

        plc.SetPublishing(true);

        Assert.Equal(2m, plc.TakeDueMessage(T0.AddSeconds(2.2))!.Tags[0].Value);
    }

    [Fact]
    public void Publishes_once_per_interval_and_never_catches_up_in_bursts()
    {
        var plc = Plc.Create(Settings(Counter), T0);
        Assert.NotNull(plc.TakeDueMessage(T0));
        Assert.Null(plc.TakeDueMessage(T0.AddSeconds(0.8)));
        Assert.NotNull(plc.TakeDueMessage(T0.AddSeconds(1)));

        Assert.NotNull(plc.TakeDueMessage(T0.AddSeconds(60)));
        Assert.Null(plc.TakeDueMessage(T0.AddSeconds(60.2)));
        Assert.Equal(2m, ValueOf(plc));
    }

    [Fact]
    public void Reconfigure_keeps_values_only_for_unchanged_tags()
    {
        var plc = Plc.Create(Settings(Counter, new("Mode", InitialValue: "1")), T0);
        Run(plc, 2);

        plc.Reconfigure(Settings(new("New", InitialValue: "9"), Counter with { Max = 50, Address = "D101" }, new("Mode", InitialValue: "5")), T0.AddSeconds(2));
        Assert.Equal([9m, 2m, 5m], plc.CurrentValues.Select(v => v.Value));

        plc.Reconfigure(Settings(Counter with { Max = 1 }), T0.AddSeconds(2)); // 目前的值 2 超出新的上限
        Assert.Equal(0m, ValueOf(plc));
    }

    // ---------- 存檔與訊息 ----------

    [Fact]
    public void Restore_continues_from_the_saved_values_or_falls_back_to_the_initial_value()
    {
        var plc = Plc.Create(Settings(Counter, new("On", "", PlcDataType.Bool, PlcTagMode.Toggle, "false")), T0);
        Run(plc, 1);
        plc.SetRunning(false);
        var def = plc.ToDefinition();

        var restored = Plc.Restore(def, T0.AddHours(1));
        Assert.Equal([1m, true], restored.CurrentValues.Select(v => v.Value));
        Assert.False(restored.Running);
        Assert.NotNull(restored.TakeDueMessage(T0.AddHours(1)));

        def.Values = new() { ["Count"] = "999" };
        Assert.Equal([0m, false], Plc.Restore(def, T0).CurrentValues.Select(v => v.Value));
    }

    [Fact]
    public void Message_format_is_stable()
    {
        var plc = Plc.Create(Settings(
            new("Ready", "M0", PlcDataType.Bool, InitialValue: "true"),
            new("溫度", "", PlcDataType.Real, InitialValue: "25.5"),
            new("Lot", "D300", PlcDataType.String, InitialValue: "A-01")), T0);

        Assert.Equal(
            """{"ts":"2026-01-01T08:00:00.0000000+00:00","running":true,"tags":[{"name":"Ready","address":"M0","value":true},{"name":"溫度","value":25.5},{"name":"Lot","address":"D300","value":"A-01"}]}""",
            MqttPayload.Serialize(plc.TakeDueMessage(T0)!));
    }
}
