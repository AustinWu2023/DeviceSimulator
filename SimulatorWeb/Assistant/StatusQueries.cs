using System.ComponentModel;
using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;
using SimulatorWeb.Components.Shared;

namespace SimulatorWeb.Assistant;

public enum DeviceKind { Itri, Cnc, Plc, PowerAnalyzer }

public enum DeviceState { Running, Paused, Idle, Stopped }

/// <summary>目前狀態的查詢。Description 會交給模型，用來選擇工具與參數</summary>
public sealed class StatusQueries(
    DeviceManager devices, PlcManager plcs, EnergyMeterManager meters, MqttBrokerManager brokers, BrokerUsage usage, TimeProvider time)
{
    private const int MaxDevices = 50;
    private const int MaxTags = 60;

    /// <summary>各種設備共同的內容，讓模型用同一種方式查詢</summary>
    private sealed record Device(
        Guid Id, string Name, DeviceKind Kind, string KindText, DeviceState State, string StateText, string Alarm,
        bool PublishEnabled, string Broker, DateTimeOffset? LastPublishedAt, string Error, IReadOnlyList<(string Item, string Value)> Details)
    {
        public bool HasProblem => Alarm.Length > 0 || Error.Length > 0;
    }

    [Description("列出設備與目前的狀態、警報。詢問有哪些設備、幾台在生產、哪些有警報或異常時使用。")]
    public ToolData ListDevices(
        [Description("設備種類：Itri（ITRI CNC）、Cnc、Plc、PowerAnalyzer（電流環）。不指定則全部")] DeviceKind? kind = null,
        [Description("Running 生產中或運轉、Paused 暫停、Idle 待機、Stopped 停止或停機。不指定則全部")] DeviceState? state = null,
        [Description("true 只列出有警報或發送異常的設備")] bool onlyProblems = false)
    {
        var matched = All().Where(d => (kind is null || d.Kind == kind) && (state is null || d.State == state) && (!onlyProblems || d.HasProblem)).ToList();
        var counts = matched.GroupBy(d => (d.KindText, d.StateText)).Select(g => $"{g.Key.KindText} {g.Key.StateText} {g.Count()} 台");
        return new("設備狀態", string.Join("，", new[] { kind is { } k ? KindText(k) : "所有設備", state is { } s ? StateText(s) : "", onlyProblems ? "有警報或異常" : "" }.Where(t => t.Length > 0)),
            ["名稱", "種類", "狀態", "警報", "發送", "MQTT 連線", "錯誤"],
            [.. matched.Take(MaxDevices).Select(d => new[] { d.Name, d.KindText, d.StateText, d.Alarm, d.PublishEnabled ? "開啟" : "停止", d.Broker, d.Error })],
            matched.Count, $"共 {matched.Count} 台，有警報 {matched.Count(d => d.Alarm.Length > 0)} 台。{string.Join("、", counts)}");
    }

    [Description("查詢單一設備目前的詳細資料：件數、警報、電流、點位目前的值等。只有目前的值，沒有歷史。")]
    public ToolData GetDevice([Description("設備名稱")] string name)
    {
        var d = NameMatcher.Find(All(), x => x.Name, name);
        (string, string)[] common =
        [
            ("名稱", d.Name), ("種類", d.KindText), ("狀態", d.StateText), ("警報", d.Alarm.Length > 0 ? d.Alarm : "無"),
            ("發送", d.PublishEnabled ? "開啟" : "停止"), ("MQTT 連線", d.Broker), ("最近發送", Text(d.LastPublishedAt)), ("錯誤", d.Error.Length > 0 ? d.Error : "無")
        ];
        var rows = common.Concat(d.Details).ToList();
        return new("設備詳細資料", d.Name, ["項目", "內容"], [.. rows.Take(common.Length + MaxTags).Select(r => new[] { r.Item1, r.Item2 })], rows.Count);
    }

    [Description("列出 MQTT 連線（Broker）是否已連線、錯誤原因與使用的設備數。")]
    public ToolData ListMqttConnections()
    {
        var all = brokers.GetAll();
        return new("MQTT 連線", "目前所有連線", ["名稱", "狀態", "位址", "使用的設備數", "錯誤"],
            [.. all.Select(b => new[] { b.Name, b.IsConnected ? "已連線" : "未連線", b.Address, usage.CountByBroker(b.Id).ToString(), b.IsConnected ? "" : b.LastError ?? "" })],
            all.Count, $"共 {all.Count} 個，已連線 {all.Count(b => b.IsConnected)} 個，未連線 {all.Count(b => !b.IsConnected)} 個");
    }

    private static string KindText(DeviceKind kind) => kind switch
    {
        DeviceKind.Itri => "ITRI CNC",
        DeviceKind.Cnc => "CNC",
        DeviceKind.Plc => "PLC",
        _ => "電流環"
    };

    private static string StateText(DeviceState state) => state switch
    {
        DeviceState.Running => "生產中或運轉",
        DeviceState.Paused => "暫停中",
        DeviceState.Idle => "待機",
        _ => "停止或停機"
    };

    /// <summary>目前所有設備的 Id 與名稱，供歷史查詢使用</summary>
    internal IEnumerable<(Guid Id, string Name)> Names() => All().Select(d => (d.Id, d.Name));

    private IEnumerable<Device> All()
    {
        // 一併說明有沒有連線，只給名稱時模型會當成連線正常
        var connected = brokers.GetAll().Where(b => b.IsConnected).Select(b => b.Id).ToHashSet();
        string Broker(Guid id, string name) => $"{name}（{(connected.Contains(id) ? "已連線" : "未連線")}）";
        return devices.GetAll().Select(d => From(d) with { Broker = Broker(d.BrokerId, d.BrokerName) })
            .Concat(plcs.GetAll().Select(p => From(p) with { Broker = Broker(p.Settings.BrokerId, p.BrokerName) }))
            .Concat(meters.GetAll().Select(m => From(m) with { Broker = Broker(m.Settings.BrokerId, m.BrokerName) }));
    }

    private static Device From(DeviceSnapshot d)
    {
        var history = (d.LastData?.Controller?.AlarmHistory ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new(d.Id, d.Name, DeviceKind.Itri, KindText(DeviceKind.Itri),
            d.State switch { ProductionState.Running => DeviceState.Running, ProductionState.Paused => DeviceState.Paused, _ => DeviceState.Idle },
            d.State.ToText(), d.ActiveAlarm is { } a ? $"{a.Code} {a.Message}" : "", d.PublishEnabled, d.BrokerName, d.LastPublishedAt, d.LastError ?? "",
            [("目前這次的件數", d.PartCount.ToString()), ("最近一次警報", history.Length > 0 ? history[^1] : "無")]);
    }

    private static Device From(PlcSnapshot p)
    {
        var state = !p.Running ? DeviceState.Stopped : p.CncState switch
        {
            CncState.Idle => DeviceState.Idle,
            CncState.FeedHold => DeviceState.Paused,
            CncState.Alarm or CncState.EmergencyStop => DeviceState.Stopped,
            _ => DeviceState.Running
        };
        var isCnc = p.Settings.IsCnc;
        var alarm = p.ActiveAlarm?.ToString() ?? (p.CncState is CncState.EmergencyStop ? "緊急停止" : "");
        return new(p.Id, p.Settings.Name, isCnc ? DeviceKind.Cnc : DeviceKind.Plc, KindText(isCnc ? DeviceKind.Cnc : DeviceKind.Plc), state,
            p.Running && p.CncState is { } cnc ? cnc.ToText() : StatusDisplay.PlcText(p.Running),
            alarm, p.PublishEnabled, p.BrokerName, p.LastPublishedAt, p.LastError ?? "",
            [("類別", p.Settings.Category.ToText()), .. p.Values.Select(v => ($"點位 {v.Name}", PlcTagRules.Format(v.Value)))]);
    }

    private static Device From(EnergyMeterSnapshot m) => new(
        m.Id, m.Settings.Name, DeviceKind.PowerAnalyzer, KindText(DeviceKind.PowerAnalyzer),
        m.State switch { LoadState.Running => DeviceState.Running, LoadState.Standby => DeviceState.Idle, _ => DeviceState.Stopped },
        m.State.ToText(), "", m.PublishEnabled, m.BrokerName, m.LastPublishedAt, m.LastError ?? "",
        [
            ("累計用電量", $"{m.TotalEnergy:0.###} kWh"),
            .. m.LastData is { } r
                ? [("最近的電流", $"{r.Current / 1000:0.00} A"), ("最近的功率", $"{r.PowerConsumption:0} W"), ("最近的電壓", $"{r.Voltage:0.0} V"), ("最近的功率因數", $"{r.PowerFactor:0.00}")]
                : Array.Empty<(string, string)>()
        ]);

    private string Text(DateTimeOffset? at) => at is { } t ? TimeZoneInfo.ConvertTime(t, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm:ss") : "尚未發送";
}

/// <summary>依名稱尋找設備。使用者常只說一部分，找不到或不只一個時列出可能的名稱讓模型反問</summary>
internal static class NameMatcher
{
    private const int MaxSuggestions = 10;

    public static T Find<T>(IEnumerable<T> items, Func<T, string> nameOf, string? name)
    {
        var all = items.ToList();
        var text = (name ?? "").Trim();
        if (text.Length == 0) throw new ToolInputException("請提供設備名稱");

        var exact = all.Where(i => string.Equals(nameOf(i), text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 0) exact = all.Where(i => nameOf(i).Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return exact[0];

        var names = (exact.Count > 0 ? exact : all).Select(i => PromptGuard.Clean(nameOf(i), 100)).Distinct().Take(MaxSuggestions).ToList();
        throw new ToolInputException(exact.Count > 0
            ? $"有多台符合的設備，請使用者選擇：{string.Join("、", names)}"
            : $"找不到「{PromptGuard.Clean(text, 100)}」這台設備。現有的設備包含：{(names.Count > 0 ? string.Join("、", names) : "（沒有）")}");
    }
}
