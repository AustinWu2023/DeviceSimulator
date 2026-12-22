using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using PlcSimulator.Models;

namespace SimulatorWeb.Components.Shared;

/// <summary>狀態在畫面上的文字、圖示與樣式，各頁面共用，避免同一個狀態顯示不一致</summary>
public static class StatusDisplay
{
    public static string ToText(this ProductionState state) => state switch
    {
        ProductionState.Running => "生產中",
        ProductionState.Paused => "暫停中",
        _ => "待機"
    };

    public static string ToIcon(this ProductionState state) => state switch
    {
        ProductionState.Running => "▶",
        ProductionState.Paused => "❚❚",
        _ => "■"
    };

    public static string ToCssClass(this ProductionState state) => state switch
    {
        ProductionState.Running => "running",
        ProductionState.Paused => "paused",
        _ => "idle"
    };

    public static string ToText(this LoadState state) => state switch
    {
        LoadState.Running => "運轉",
        LoadState.Standby => "待機",
        _ => "停機"
    };

    public static string ToIcon(this LoadState state) => state switch
    {
        LoadState.Running => "▶",
        LoadState.Standby => "■",
        _ => "○"
    };

    public static string PlcText(bool running) => running ? "RUN" : "STOP";

    public static string PlcIcon(bool running) => running ? "▶" : "■";

    public static string PlcCssClass(bool running) => running ? "running" : "idle";

    public static string ToText(this PlcTagMode mode) => mode switch
    {
        PlcTagMode.Increment => "遞增",
        PlcTagMode.Random => "隨機",
        PlcTagMode.Toggle => "切換",
        PlcTagMode.Linked => "連動",
        _ => "固定"
    };

    public static string ToText(this PlcCategory category) => category == PlcCategory.Fanuc ? "FANUC" : "通用";

    public static string ToText(this FanucState state) => state switch
    {
        FanucState.Machining => "加工中",
        FanucState.FeedHold => "進給保持",
        FanucState.Alarm => "警報",
        FanucState.EmergencyStop => "緊急停止",
        _ => "待機"
    };

    public static string ToText(this FanucSignal signal) => signal switch
    {
        FanucSignal.AutoOperation => "自動運轉中",
        FanucSignal.CycleStart => "循環啟動中",
        FanucSignal.FeedHold => "進給保持中",
        FanucSignal.ServoReady => "伺服準備完成",
        FanucSignal.Alarm => "警報中",
        FanucSignal.EmergencyStop => "緊急停止（true 為正常）",
        FanucSignal.RunStatus => "運轉狀態",
        FanucSignal.ProgramName => "程式名稱",
        FanucSignal.ToolNumber => "刀具編號",
        FanucSignal.SpindleSpeed => "主軸轉速",
        FanucSignal.SpindleLoad => "主軸負載",
        FanucSignal.FeedRate => "進給速度",
        FanucSignal.AbsoluteX => "X 絕對座標",
        FanucSignal.AbsoluteY => "Y 絕對座標",
        FanucSignal.AbsoluteZ => "Z 絕對座標",
        FanucSignal.MachineX => "X 機械座標",
        FanucSignal.MachineY => "Y 機械座標",
        FanucSignal.MachineZ => "Z 機械座標",
        FanucSignal.PartCount => "加工件數",
        FanucSignal.CycleTime => "循環時間",
        FanucSignal.OperationTime => "累計加工時間",
        FanucSignal.AlarmNumber => "警報號碼",
        FanucSignal.AlarmMessage => "警報訊息",
        _ => signal.ToString()
    };
}
