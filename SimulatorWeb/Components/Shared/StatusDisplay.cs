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
        _ => "固定"
    };
}
