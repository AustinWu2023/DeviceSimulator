namespace EnergyMeterSimulator.Models;

/// <summary>電流環所量測機台的用電狀態（由使用者手動切換）</summary>
public enum LoadState
{
    /// <summary>停機：有電壓，但電流與功率為 0</summary>
    Off,

    /// <summary>待機：以待機電流用電</summary>
    Standby,

    /// <summary>運轉：依加工循環用電，最大到運轉電流</summary>
    Running
}

/// <summary>
/// 電流環的存檔格式（JSON）。只是資料載體，業務規則在 <see cref="EnergyMeterSimulator.Simulation.EnergyMeter"/>。
/// 新增欄位時要給預設值，讓舊的存檔仍能讀取。
/// </summary>
public sealed class EnergyMeterDefinition
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string TopicPrefix { get; set; } = "";

    /// <summary>MQTT 連線 Id，Guid.Empty 代表系統預設連線</summary>
    public Guid BrokerId { get; set; }

    public int IntervalMs { get; set; } = 3000;
    public double Voltage { get; set; } = 220;
    public double RunningCurrent { get; set; } = 10;
    public double StandbyCurrent { get; set; } = 1.5;
    public bool Reversed { get; set; }
    public LoadState State { get; set; } = LoadState.Standby;
    public bool PublishEnabled { get; set; } = true;

    /// <summary>上次存檔時的累計用電量（kWh）</summary>
    public double TotalEnergy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
