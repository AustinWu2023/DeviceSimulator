using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using MqttBrokerManagement;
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

    public static string ToText(this PlcCategory category) => category switch
    {
        PlcCategory.Fanuc => "FANUC",
        PlcCategory.Mazak => "Mazak",
        PlcCategory.Sinumerik => "SINUMERIK",
        PlcCategory.S7 => "SIMATIC S7",
        PlcCategory.MitsubishiCnc => "三菱 M80 / M800",
        PlcCategory.Melsec => "三菱 MELSEC",
        PlcCategory.Sysmac => "歐姆龍 SYSMAC",
        _ => "通用"
    };

    public static string ToText(this ProductionSourceType type) => type switch
    {
        ProductionSourceType.Itri => "ITRI",
        _ => "CNC"
    };

    public static string ToText(this ProductionRunStatus status) => status switch
    {
        ProductionRunStatus.Running => "▶ 加工中",
        ProductionRunStatus.Paused => "❚❚ 暫停中",
        _ => "■ 已結束"
    };

    public static string ToCssClass(this ProductionRunStatus status) => status switch
    {
        ProductionRunStatus.Running => "running",
        ProductionRunStatus.Paused => "paused",
        _ => "idle"
    };

    public static string ToText(this ProductionEventType type) => type switch
    {
        ProductionEventType.Started => "開始",
        ProductionEventType.Paused => "暫停",
        ProductionEventType.Resumed => "繼續",
        ProductionEventType.AlarmRaised => "發生警報",
        ProductionEventType.AlarmCleared => "解除警報",
        _ => "結束"
    };

    public static string ToText(this ProductionPauseReason reason) => reason switch
    {
        ProductionPauseReason.Manual => "手動暫停",
        ProductionPauseReason.PowerOff => "停止發送（關機）",
        ProductionPauseReason.FeedHold => "進給保持",
        ProductionPauseReason.Alarm => "警報",
        ProductionPauseReason.EmergencyStop => "緊急停止",
        _ => "PLC 切換為 STOP"
    };

    public static string ToText(this CncState state) => state switch
    {
        CncState.Machining => "加工中",
        CncState.FeedHold => "進給保持",
        CncState.Alarm => "警報",
        CncState.EmergencyStop => "緊急停止",
        _ => "待機"
    };

    public static string ToText(this CncSignal signal) => signal switch
    {
        CncSignal.AutoOperation => "自動運轉中",
        CncSignal.CycleStart => "循環啟動中",
        CncSignal.FeedHold => "進給保持中",
        CncSignal.ServoReady => "伺服準備完成",
        CncSignal.Alarm => "警報中",
        CncSignal.EmergencyStop => "緊急停止（true 為正常）",
        CncSignal.RunStatus => "運轉狀態",
        CncSignal.ProgramName => "程式名稱",
        CncSignal.ToolNumber => "刀具編號",
        CncSignal.SpindleSpeed => "主軸轉速",
        CncSignal.SpindleLoad => "主軸負載",
        CncSignal.FeedRate => "進給速度",
        CncSignal.AbsoluteX => "X 絕對座標",
        CncSignal.AbsoluteY => "Y 絕對座標",
        CncSignal.AbsoluteZ => "Z 絕對座標",
        CncSignal.MachineX => "X 機械座標",
        CncSignal.MachineY => "Y 機械座標",
        CncSignal.MachineZ => "Z 機械座標",
        CncSignal.PartCount => "加工件數",
        CncSignal.CycleTime => "循環時間",
        CncSignal.OperationTime => "累計加工時間",
        CncSignal.ProgramStatus => "程式狀態代號（2 停止、3 執行中、5 中止）",
        CncSignal.ChannelStatus => "通道狀態代號（0 重置、1 執行中、2 中斷）",
        CncSignal.ChannelAlarm => "通道警報代號（0 無、2 有）",
        CncSignal.AlarmType => "警報類別",
        CncSignal.AlarmNumber => "警報號碼",
        CncSignal.AlarmMessage => "警報訊息",
        CncSignal.ControllerMode => "運轉模式",
        CncSignal.EmergencyStopStatus => "緊急停止（ARMED / TRIGGERED）",
        CncSignal.Condition => "警報狀態（NORMAL / FAULT）",
        _ => signal.ToString()
    };
}
