namespace PlcSimulator.Models;

/// <summary>
/// PLC 的存檔格式（JSON）。只是資料載體，業務規則在 <see cref="PlcSimulator.Simulation.Plc"/>。
/// 新增欄位時要給預設值，讓舊的存檔仍能讀取。
/// </summary>
public sealed class PlcDefinition
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public PlcCategory Category { get; set; } = PlcCategory.Generic;
    public string TopicPrefix { get; set; } = "";

    /// <summary>MQTT 連線 Id，Guid.Empty 代表系統預設連線</summary>
    public Guid BrokerId { get; set; }

    public int IntervalMs { get; set; } = 1000;
    public List<PlcTag> Tags { get; set; } = [];

    /// <summary>true 為 RUN，false 為 STOP</summary>
    public bool Running { get; set; } = true;

    public bool PublishEnabled { get; set; } = true;

    /// <summary>上次存檔時各點位的目前值（點位名稱 → 值）</summary>
    public Dictionary<string, string> Values { get; set; } = [];

    /// <summary>CNC 的狀態，只有 FANUC 才有</summary>
    public FanucCncDefinition? Cnc { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
