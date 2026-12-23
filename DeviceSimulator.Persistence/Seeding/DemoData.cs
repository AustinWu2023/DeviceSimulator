using DeviceSimulator.Persistence.Entities;
using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Persistence.Seeding;

/// <summary>
/// 第一次使用時的範例設備。用各設備自己的方法操作出想要的狀態，資料才會符合業務規則。
/// 全部停止發送，使用者在畫面上開啟後才會把模擬資料送到 MQTT。
/// </summary>
internal static class DemoData
{
    private const string Prefix = "demo/line1";

    public static IEnumerable<BaseEntity> Create(IMachineSignals signals, DateTimeOffset now)
    {
        // 建立時間各差一秒，畫面才會依這個順序顯示
        var start = now.AddHours(-1);

        var idle = Device.Create(new DeviceSettings("Demo-CNC-01", Prefix, Device.DefaultBrokerId, 5000), signals, start);
        idle.PowerOff(now);
        yield return ItriDeviceEntity.Create(idle.ToDefinition(now));

        var paused = Device.Create(new DeviceSettings("Demo-CNC-02", Prefix, Device.DefaultBrokerId, 5000), signals, start.AddSeconds(1));
        paused.StartProduction(now.AddMinutes(-10)); // 每 5 秒一件，10 分鐘 120 件
        paused.RaiseAlarm(AlarmType.Find("2002")!, now.AddMinutes(-7));
        paused.ClearAlarm(now.AddMinutes(-6));
        paused.RaiseAlarm(AlarmType.Find("2003")!, now.AddMinutes(-3));
        paused.ClearAlarm(now.AddMinutes(-2));
        paused.PauseProduction(now);
        paused.PowerOff(now);
        yield return ItriDeviceEntity.Create(paused.ToDefinition(now));

        yield return Meter("demo-meter-01", LoadState.Running, start.AddSeconds(2));
        yield return Meter("demo-meter-02", LoadState.Standby, start.AddSeconds(3));

        yield return Controller("demo-fanuc-01", PlcCategory.Fanuc, start.AddSeconds(4));
        yield return Controller("demo-s7-01", PlcCategory.S7, start.AddSeconds(5));
    }

    private static EnergyMeterEntity Meter(string name, LoadState state, DateTimeOffset createdAt)
    {
        var meter = EnergyMeter.Create(new EnergyMeterSettings(name, EnergyMeterManager.DefaultPrefix(Prefix), Guid.Empty, 3000,
            Voltage: 220, RunningCurrent: 10, StandbyCurrent: 1.5, Reversed: false), initialEnergy: 0, createdAt);
        meter.SwitchTo(state, createdAt);
        meter.Disconnect(createdAt);
        return EnergyMeterEntity.Create(meter.ToDefinition(createdAt));
    }

    private static PlcEntity Controller(string name, PlcCategory category, DateTimeOffset createdAt)
    {
        // CNC 類別新增後就是加工中
        var plc = Plc.Create(new PlcSettings(name, PlcManager.DefaultPrefix(Prefix), Guid.Empty, 1000,
            PlcManager.DefaultTagsOf(category), category), createdAt);
        plc.SetPublishing(false);
        return PlcEntity.Create(plc.ToDefinition());
    }
}
