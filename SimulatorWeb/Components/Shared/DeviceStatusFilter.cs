using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;

namespace SimulatorWeb.Components.Shared;

/// <summary>ITRI 設備的狀態篩選，戰情看板與 ITRI 頁共用</summary>
public static class DeviceStatusFilter
{
    public const string All = "all";

    public static readonly IReadOnlyList<(string Key, string Label)> Options =
    [
        (All, "全部"),
        ("running", "生產中"),
        ("paused", "暫停中"),
        ("idle", "待機"),
        ("off", "停止發送"),
        ("error", "發送異常")
    ];

    public static bool Matches(DeviceSnapshot device, string key) => key switch
    {
        "running" => device.State == ProductionState.Running,
        "paused" => device.State == ProductionState.Paused,
        "idle" => device.State == ProductionState.Idle,
        "off" => !device.PublishEnabled,
        "error" => device.LastError is not null,
        _ => true
    };
}
